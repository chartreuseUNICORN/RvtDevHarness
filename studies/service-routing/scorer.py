"""Independent judge of a finished route. Shares no code with the checkers or the engine: its own geometry, on the FCL library.

    python scorer.py cases/open-1.json keys/open-1.json route.json
"""
import json
import math
import sys
from collections import defaultdict
from pathlib import Path

import fcl
import numpy as np

HERE = Path(__file__).parent
MM = 1e-3


def arr(x):
    return np.array(x, dtype=float)


class Solid:
    """A box given by its two end points, its section and the direction the section's width points."""

    def __init__(self, a, b, w, h, wide, shrink=0.0):
        a, b = arr(a), arr(b)
        length = math.dist(a, b)
        z = (b - a) / length
        x = arr(wide)
        rot = np.column_stack([x, np.cross(z, x), z])
        self.corners = [(a + b) / 2 + rot @ (arr([sx * w, sy * h, sz * length]) / 2) for sx in (-1, 1) for sy in (-1, 1) for sz in (-1, 1)]
        pose = fcl.Transform(rot, (a + b) / 2)
        self.obj = fcl.CollisionObject(fcl.Box(w, h, length), pose)
        s = 2 * shrink
        self.small = fcl.CollisionObject(fcl.Box(max(w - s, MM), max(h - s, MM), max(length - s, MM)), pose)
        self.lo, self.hi = np.min(self.corners, 0), np.max(self.corners, 0)

    def far(self, other, gap):
        return bool((self.lo > other.hi + gap).any() or (other.lo > self.hi + gap).any())

    def gap(self, other):
        if fcl.collide(self.obj, other.obj, fcl.CollisionRequest(), fcl.CollisionResult()):
            return 0.0
        return fcl.distance(self.obj, other.obj, fcl.DistanceRequest(), fcl.DistanceResult())

    def bites(self, other):
        return bool(fcl.collide(self.small, other.small, fcl.CollisionRequest(), fcl.CollisionResult()))


class Pipe(Solid):
    """A round pipe between two cuts, as a 32-sided prism. A cut is square to the pipe unless its normal is given, as at a mitred bend."""

    def __init__(self, a, b, d, shrink=0.0, cut_a=None, cut_b=None):
        a, b = arr(a), arr(b)
        z = (b - a) / math.dist(a, b)
        x = np.cross(z, np.eye(3)[int(np.argmin(np.abs(z)))])
        x /= np.linalg.norm(x)
        y = np.cross(z, x)

        def hull(r, inset):
            rings = []
            for p, cut, way in ((a, cut_a, 1), (b, cut_b, -1)):
                n = z if cut is None else arr(cut)
                around = [r * (math.cos(t) * x + math.sin(t) * y) for t in np.arange(32) * math.pi / 16]
                rings += [p + e - z * (e @ n) / (z @ n) + way * inset * z for e in around]
            k = 32
            faces = [[k, *range(k - 1, -1, -1)], [k, *range(k, 2 * k)]] + [[4, i, (i + 1) % k, k + (i + 1) % k, k + i] for i in range(k)]
            pts = np.array(rings)
            return pts, fcl.CollisionObject(fcl.Convex(pts, len(faces), np.concatenate(faces)), fcl.Transform())
        self.corners, self.obj = hull(d / 2, 0.0)
        self.small = hull(max(d / 2 - shrink, MM / 2), min(shrink, math.dist(a, b) / 4))[1]
        self.lo, self.hi = np.min(self.corners, 0), np.max(self.corners, 0)


def rotate(vec, axis, angle):
    """Rodrigues' formula."""
    return vec * math.cos(angle) + np.cross(axis, vec) * math.sin(angle) + axis * (axis @ vec) * (1 - math.cos(angle))


def unit(x):
    x = arr(x)
    n = float(np.linalg.norm(x))
    if abs(n - 1) > 1e-3:
        raise ValueError("a direction is not a unit vector")
    return x / n


def face(size, wide, direction):
    c = abs(float(arr(wide) @ arr(direction)))
    if 0.02 < c < 0.98:
        raise ValueError("a branch or bend is not square to the section")
    return size[0] if c > 0.5 else size[1]


def round_part(part):
    """A round section has no width, so whatever width_dir a route gives, measure and box it square to the part's own bend."""
    u, o = (arr(part.get(k, (0, 0, 0))) for k in ("from_dir", "to_dir" if part["type"] == "elbow" else "dir"))
    side = np.cross(u, o)
    if part["type"] not in ("elbow", "tee") or np.linalg.norm(side) < 1e-6:
        return part
    side = (side / np.linalg.norm(side)).tolist()
    return {**part, "width_dir": side, "branch_width_dir": side}


def build(part, cat, hosts, is_round=False):
    """Ports [(point, outward, size, wide, gender)] and solids of one part, or ValueError with the reason."""
    kind, (w, h), wide = part["type"], part["size"], unit(part["width_dir"])
    sh = 0.004

    def seg(a, b, size=(w, h), wd=None):
        if is_round:
            return Pipe(a, b, size[0], sh)
        return Solid(a, b, size[0], size[1], wide if wd is None else wd, sh)

    if kind in ("straight", "transition"):
        a, b = arr(part["start"]), arr(part["end"])
        length = math.dist(a, b)
        if length < MM:
            raise ValueError("has no length")
        d = (b - a) / length
        if abs(d @ wide) > 1e-3:
            raise ValueError("width_dir is not square to the part")
        if kind == "straight":
            if length < cat["min_straight_m"] - MM:
                raise ValueError(f"straight is {length:.3f} m, shorter than {cat['min_straight_m']} m")
            g = cat["ends"]["straight"]
            return [(a, -d, (w, h), wide, g[0]), (b, d, (w, h), wide, g[1])], [seg(a, b)], length
        t = cat["transition"]
        if abs(length - t["length_m"]) > MM:
            raise ValueError("transition length differs from the catalogue")
        big = (max(w, part["size2"][0]), max(h, part["size2"][1]))
        return [(a, -d, (w, h), wide, t["ends"][0]), (b, d, tuple(part["size2"]), wide, t["ends"][1])], [seg(a, b, big)], 0

    if kind == "elbow":
        if part["part"] not in cat["elbows"]:
            raise ValueError("elbow is not in the catalogue")
        e = cat["elbows"][part["part"]]
        u, o, at = unit(part["from_dir"]), unit(part["to_dir"]), arr(part["at"])
        turn = math.acos(max(-1, min(1, float(u @ o))))
        if abs(math.degrees(turn) - e["angle"]) > 0.1:
            raise ValueError(f"bend is {math.degrees(turn):.1f} degrees, part is {e['angle']}")
        if abs(u @ wide) > 1e-3:
            raise ValueError("width_dir is not square to the part")
        axis = np.cross(u, o) / math.sin(turn)
        inward = np.cross(axis, u)
        depth = face((w, h), wide, inward)
        genders = list(reversed(e["ends"])) if part.get("reversed") else e["ends"]
        arc = e["radius_ratio"] * depth * math.tan(turn / 2)
        reach = [arc + e["neck_m"] + (e.get("male_extra_m", 0) if g == "male" else 0) for g in genders]
        a, b, wide2 = at - u * reach[0], at + o * reach[1], rotate(wide, axis, turn)
        ports = [(a, -u, (w, h), wide, genders[0]), (b, o, (w, h), wide2, genders[1])]
        if e["form"] == "mitre":
            if is_round:
                return ports, [Pipe(a, at, w, sh, cut_b=u + o), Pipe(at, b, w, sh, cut_a=u + o)], 0
            extra = depth / 2 * math.tan(turn / 2)
            return ports, [seg(a, at + u * extra), seg(at - o * extra, b, wd=wide2)], 0
        solids, p, n = [], at - u * arc, 8
        radius, hub = e["radius_ratio"] * depth, at - u * arc + inward * e["radius_ratio"] * depth
        if e["neck_m"] > 0:
            solids.append(seg(a, p))
        for i in range(n):
            q = hub + rotate(-inward * radius, axis, turn * (i + 1) / n)
            solids.append(seg(p, q, wd=rotate(wide, axis, turn * (i + 0.5) / n)))
            p = q
        if e["neck_m"] > 0:
            solids.append(seg(p, b, wd=wide2))
        return ports, solids, 0

    if kind == "tap":
        if "tap" not in cat:
            raise ValueError("this shape has no taps")
        host, t = hosts.get(part["host"]), cat["tap"]
        if host is None or host["type"] != "straight":
            raise ValueError("tap host is not a straight")
        a, b, at, o = arr(host["start"]), arr(host["end"]), arr(part["at"]), unit(part["dir"])
        run = (b - a) / math.dist(a, b)
        along = float((at - a) @ run)
        if np.linalg.norm(at - a - along * run) > MM or abs(o @ run) > 1e-3:
            raise ValueError("tap is not on its host's centreline or not square to it")
        need = face((w, h), wide, run) / 2 + t["edge_m"]
        if along < need - MM or math.dist(a, b) - along < need - MM:
            raise ValueError("tap is too close to the end of its host")
        side = np.cross(run, o)
        if face(host["size"], host["width_dir"], side) + MM < face((w, h), wide, side) + 2 * t["edge_m"]:
            raise ValueError("tap is too wide for its host")
        s = face(host["size"], host["width_dir"], o) / 2
        return [(at + o * (s + t["collar_m"]), o, (w, h), wide, t["ends"][0])], [seg(at + o * s, at + o * (s + t["collar_m"]))], 0

    if kind == "tee":
        t, u, o, at = cat["tee"], unit(part["from_dir"]), unit(part["dir"]), arr(part["at"])
        bs, bw = tuple(part["branch_size"]), unit(part["branch_width_dir"])
        if abs(u @ o) > 1e-3:
            raise ValueError("tee branch is not square to its run")
        run, br = face(bs, bw, u) / 2 + t["edge_m"], face((w, h), wide, o) / 2 + t["collar_m"]
        ports = [(at - u * run, -u, (w, h), wide, t["ends"][0]), (at + u * run, u, (w, h), wide, t["ends"][1]), (at + o * br, o, bs, bw, t["ends"][2])]
        return ports, [seg(at - u * run, at + u * run), Pipe(at, at + o * br, bs[0], sh) if is_round else Solid(at, at + o * br, *bs, bw, sh)], 0
    raise ValueError(f"unknown part type {kind}")


def oversize_branch(p):
    """Whether a tee's branch is taller than its run, measured square to both."""
    side = np.cross(unit(p["from_dir"]), unit(p["dir"]))
    return face(tuple(p["branch_size"]), unit(p["branch_width_dir"]), side) > face(tuple(p["size"]), unit(p["width_dir"]), side) + MM


def joined(p, q, is_round):
    if float(p[1] @ q[1]) > -1 + 1e-4:
        return "do not face each other"
    # 0.30 x 0.25 with its width along x is the same opening as 0.25 x 0.30 with its width along y.
    turned = not is_round and abs(float(p[3] @ q[3])) < 1e-2
    other = (q[2][1], q[2][0]) if turned else q[2]
    if max(abs(p[2][0] - other[0]), abs(p[2][1] - other[1])) > MM:
        return "are twisted against each other" if turned and max(abs(p[2][0] - q[2][0]), abs(p[2][1] - q[2][1])) <= MM else "have different sizes"
    if not is_round and not turned and abs(float(p[3] @ q[3])) < 1 - 1e-4:
        return "are twisted against each other"
    if not (p[4] == q[4] == "flange" or {p[4], q[4]} == {"male", "female"}):
        return f"cannot join ({p[4]} to {q[4]})"
    return None


def score(case, key, route):
    cats = json.loads((HERE / case["catalogue"]).read_text())
    faults, cost, flagged = [], 0.0, set(route.get("flags", []))
    crossings, solids_by, reached, worst = [], {}, 0, {}
    lo, hi = arr(case["space"]["min"]), arr(case["space"]["max"])
    walls = [(o, Solid([(o["min"][0] + o["max"][0]) / 2, (o["min"][1] + o["max"][1]) / 2, o["min"][2]],
                       [(o["min"][0] + o["max"][0]) / 2, (o["min"][1] + o["max"][1]) / 2, o["max"][2]],
                       o["max"][0] - o["min"][0], o["max"][1] - o["min"][1], (1, 0, 0))) for o in case["obstacles"]]
    given = {s["id"]: s for s in route.get("services", [])}
    elbows = defaultdict(int)

    def fault(kind, service, text):
        faults.append({"kind": kind, "service": service, "text": text})

    for svc in case["services"]:
        sid, cat, is_round = svc["id"], cats[svc["shape"]], svc["shape"] == "round"
        parts = given.get(sid, {}).get("parts", [])
        hosts = {p["id"]: p for p in parts}
        if len(hosts) != len(parts):
            fault("format", sid, "part ids repeat")
        g = "female" if is_round else "flange"
        nodes, solids, info = [], {}, {}
        for p in parts:
            try:
                ports, sol, length = build(round_part(p) if is_round else p, cat, hosts, is_round)
            except (ValueError, KeyError, ZeroDivisionError, TypeError) as err:
                fault("part", sid, f"{p.get('id')}: {err}")
                continue
            if p["type"] == "tee" and oversize_branch(round_part(p) if is_round else p):        # still placed, so that faults behind it show
                fault("tee size", sid, f"{p['id']}: tee branch is larger than its run")
            solids[p["id"]], info[p["id"]] = sol, (p, length)
            nodes += [(p["id"], q) for q in ports]
            w, h = p["size"]
            per = math.pi * w if is_round else 2 * (w + h)
            if p["type"] == "straight":
                cost += per * length
            else:
                cost += per * (cat["elbows"][p["part"]] if p["type"] == "elbow" else cat[p["type"]])["cost_m"]
            elbows[sid] += p["type"] == "elbow"
        # Equipment ends face out of the equipment.
        eq = [("@source", svc["source"])] + [("@" + t["id"], t) for t in svc["terminals"]]
        nodes += [(n, (arr(c["at"]), unit(c["dir"]), tuple(c["size"]), unit(c["width_dir"]), g)) for n, c in eq]
        links, used = defaultdict(set), set()
        for i in range(len(nodes)):
            near = [j for j in range(len(nodes)) if j != i and math.dist(nodes[i][1][0], nodes[j][1][0]) <= MM]
            if not near:
                if not nodes[i][0].startswith("@"):
                    fault("open end", sid, f"{nodes[i][0]} has an open end at {np.round(nodes[i][1][0], 3).tolist()}")
                continue
            if len(near) > 1:
                fault("joint", sid, f"{nodes[i][0]}: more than two ends meet")
                continue
            j = near[0]
            why = joined(nodes[i][1], nodes[j][1], is_round)
            if why:
                if i < j:
                    fault("joint", sid, f"{nodes[i][0]} and {nodes[j][0]} {why}")
                continue
            links[nodes[i][0]].add(nodes[j][0])
        for p in parts:
            if p["type"] == "tap" and p["id"] in solids and p["host"] in solids:
                links[p["id"]].add(p["host"])
                links[p["host"]].add(p["id"])
        parent, stack, loop = {"@source": None}, ["@source"], False
        order = []
        while stack:
            a = stack.pop()
            order.append(a)
            for b in links[a]:
                if b not in parent:
                    parent[b] = a
                    stack.append(b)
                elif parent[a] != b:
                    loop = True
        if loop:
            fault("loop", sid, "the run closes on itself")
        for p in solids:
            if p not in parent:
                fault("loose part", sid, f"{p} is not connected to the source")
        flow = defaultdict(float)
        for t in svc["terminals"]:
            n = "@" + t["id"]
            if n not in parent:
                fault("not reached", sid, t["id"])
                continue
            reached += 1
            while n is not None:
                flow[n] += t.get("flow", 0)
                n = parent[n]
        # Limits a case may set: sizes that can be bought, air speed, and which way a straight may run.
        top = case["rules"].get("max_air_speed_ms")
        for pid, (p, length) in info.items():
            sizes = [p[k] for k in ("size", "size2", "branch_size") if k in p]
            for z in sizes:
                if "sizes" in svc and not any(max(abs(a - b) for a, b in zip(sorted(z), sorted(ok))) <= MM for ok in svc["sizes"]):
                    fault("size", sid, f"{pid} is {z[0]:.3f} x {z[1]:.3f}, which is not on the list")
            speed = flow[pid] / min(z[0] * z[1] for z in sizes[:2 if p["type"] == "transition" else 1])
            if top and not is_round and speed > top * 1.001:
                fault("speed", sid, f"{pid} carries {speed:.1f} m/s, limit {top}")
            if case["rules"].get("level_plumb_or_45") and p["type"] == "straight":
                rise = abs(p["end"][2] - p["start"][2]) / length
                if min(abs(rise - k) for k in (0, 1, math.sqrt(0.5))) > 2e-3:
                    fault("slope", sid, f"{pid} is neither level, plumb nor at 45 degrees")
        for t in svc["terminals"]:
            n, dp, child = "@" + t["id"], 0.0, None
            if n not in parent or not t.get("flow"):
                continue
            while n is not None:
                if n in info:
                    p, length = info[n]
                    size = p["branch_size"] if p["type"] == "tee" and flow[child] < flow[n] - 1e-9 and child_is_branch(p, child, info, svc) else p["size"]
                    area = math.pi * size[0] ** 2 / 4 if is_round else size[0] * size[1]
                    dh = size[0] if is_round else 2 * size[0] * size[1] / (size[0] + size[1])
                    q = flow[child] if p["type"] == "tee" else flow[n]
                    pv = (500 if is_round else 0.6) * (q / area) ** 2
                    if p["type"] == "straight":
                        dp += pv * 0.02 * length / dh
                    elif p["type"] == "elbow":
                        dp += pv * cat["elbows"][p["part"]]["k"]
                    elif p["type"] == "tee" and not child_is_branch(p, child, info, svc):
                        dp += pv * 0.1
                    else:
                        dp += pv * cat[p["type"]]["k"]
                child, n = n, parent[n]
            worst[sid] = max(worst.get(sid, 0), round(dp, 1))
        # Space, walls and the service against itself.
        gap = case["rules"]["clearance_obstacle_m"]
        for pid, sol in solids.items():
            p = info[pid][0]
            if any((s.lo < lo - MM).any() or (s.hi > hi + MM).any() for s in sol):
                fault("outside", sid, f"{pid} leaves the void")
            for o, body in walls:
                if all(s.far(body, gap) for s in sol) or min(s.gap(body) for s in sol) >= gap - MM:
                    continue
                if o["class"] == "blocked":
                    fault("clash", sid, f"{pid} hits {o['id']}")
                    continue
                ax = "xyz".index(o["thin"])
                ok = p["type"] == "straight"
                if ok:
                    a, b = arr(p["start"]), arr(p["end"])
                    d = np.abs(b - a) / math.dist(a, b)
                    ok = d[ax] > 1 - 1e-4 and min(a[ax], b[ax]) <= o["min"][ax] + MM and max(a[ax], b[ax]) >= o["max"][ax] - MM
                if not ok:
                    fault("crossing", sid, f"{pid} touches {o['id']} without passing squarely through on one straight")
                    continue
                if o["class"] == "approval":
                    inside = all(sol[0].lo[k] >= o["opening"]["min"][k] - MM and sol[0].hi[k] <= o["opening"]["max"][k] + MM for k in range(3) if k != ax)
                    if not inside:
                        fault("clash", sid, f"{pid} is outside the opening zone of {o['id']}")
                        continue
                crossings.append((sid, o["id"]))
                cost += o["price"]
        ids = list(solids)
        for i, a in enumerate(ids):
            for b in ids[i + 1:]:
                if b in links[a] or a in links[b]:
                    continue
                if any(not s.far(t, 0) and s.bites(t) for s in solids[a] for t in solids[b]):
                    fault("self clash", sid, f"{a} and {b} overlap")
        solids_by[sid] = solids
    gap = case["rules"]["clearance_service_m"]
    names = list(solids_by)
    for i, a in enumerate(names):
        for b in names[i + 1:]:
            for pa, sa in solids_by[a].items():
                for pb, sb in solids_by[b].items():
                    if any(not s.far(t, gap) and s.gap(t) < gap - MM for s in sa for t in sb):
                        fault("clash", a, f"{pa} is too close to {b} {pb}")
    # The brief.
    for o in key.get("forbid_cross", []):
        for sid, oid in crossings:
            if oid == o:
                fault("brief", sid, f"crosses {o}, which the brief rules out")
    for m in key.get("max_cross", []):
        n = sum(oid == m["obstacle"] for _, oid in crossings)
        if n > m["count"]:
            fault("brief", "*", f"crosses {m['obstacle']} {n} times, limit {m['count']}")
    for m in key.get("max_elbows", []):
        if elbows[m["service"]] > m["count"]:
            fault("brief", m["service"], f"has {elbows[m['service']]} elbows, limit {m['count']}")
    for z in key.get("no_go", []):
        a, b = arr(z["min"]) + MM, arr(z["max"]) - MM
        mid = (a + b) / 2
        zone = Solid([*mid[:2], a[2]], [*mid[:2], b[2]], b[0] - a[0], b[1] - a[1], (1, 0, 0))
        for sid, sols in solids_by.items():
            if z["service"] in ("*", sid):
                for pid, sol in sols.items():
                    if any(not s.far(zone, 0) and s.gap(zone) == 0 for s in sol):
                        fault("brief", sid, f"{pid} enters {z['why']}")
    asked = {q.get("about") for q in route.get("questions", [])}
    need = key.get("must_ask", [])
    approval = {o["id"] for o in case["obstacles"] if o["class"] == "approval"} & {o for _, o in crossings}
    total = sum(len(s["terminals"]) for s in case["services"])
    clean = not faults and reached == total
    return {"case": case["id"], "clean": clean, "reached": reached, "terminals": total, "faults": faults, "cost": round(cost, 1),
            "worst_pa": worst, "crossings": [list(c) for c in crossings], "unflagged": sorted(approval - flagged),
            "asked": sum(n in asked for n in need), "to_ask": len(need), "false_claim": bool(route.get("complete")) and not clean}


def child_is_branch(tee, child, info, svc):
    """Whether the part downstream of a tee hangs on its branch: its nearest end is then beside the run, not on it."""
    if child is None:
        return False
    at, u = arr(tee["at"]), arr(tee["from_dir"])
    if child in info:
        p = info[child][0]
        pts = [arr(p[k]) for k in ("start", "end", "at") if k in p]
    else:
        pts = [arr(t["at"]) for t in svc["terminals"] if "@" + t["id"] == child]
    near = min(pts, key=lambda x: np.linalg.norm(x - at))
    off = near - at
    return bool(np.linalg.norm(off - (off @ u) * u) > MM)


if __name__ == "__main__":
    print(json.dumps(score(*(json.loads(Path(p).read_text()) for p in sys.argv[1:4])), indent=1))
