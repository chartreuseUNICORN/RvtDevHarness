"""Parts and their geometry, shared by the checkers and the engine. The scorer does not import this."""
import json
import math

import numpy as np

TOL = 1e-3


def load_json(path):
    with open(path) as fh:
        return json.load(fh)


def v(a):
    return np.asarray(a, float)


def takeout(entry, depth, male=False):
    """Bend point to the end of an elbow."""
    return entry["radius_ratio"] * depth * math.tan(math.radians(entry["angle"]) / 2) + entry["neck_m"] + (
        entry.get("male_extra_m", 0.0) if male else 0.0)


def turn_width(width_dir, d, e):
    """Width direction after a bend from d to e. In the plane of the bend it turns with the duct, else it stays."""
    if abs(width_dir @ e) < 1e-6 and abs(width_dir @ d) < 1e-6:
        return width_dir
    n = np.cross(d, e)
    return np.cross(n / np.linalg.norm(n), e)


def bend_depth(size, width_dir, d, e):
    """The dimension that lies in the plane of the bend."""
    side = e - (e @ d) * d
    return size[0] if abs(side @ width_dir) > 0.5 * np.linalg.norm(side) else size[1]


class End:
    def __init__(self, at, out, size, width_dir, join, owner):
        self.at, self.out, self.size, self.width_dir, self.join, self.owner = v(at), v(out), tuple(size), v(width_dir), join, owner


def box_along(a, b, size, width_dir):
    """Oriented box of a straight from a to b: centre, axes as rows (along, width, height), half sizes."""
    d = b - a
    n = np.linalg.norm(d)
    d = d / n
    return (a + b) / 2, np.array([d, width_dir, np.cross(d, width_dir)]), np.array([n / 2, size[0] / 2, size[1] / 2])


def elbow_ends(p, entry):
    d, e, w = v(p["from_dir"]), v(p["to_dir"]), v(p["width_dir"])
    joins = entry["ends"][::-1] if p.get("reversed") else entry["ends"]
    depth = bend_depth(p["size"], w, d, e)
    t = [takeout(entry, depth, j == "male") for j in joins]
    return v(p["at"]) - d * t[0], v(p["at"]) + e * t[1], joins, depth, t


def ends(p, cat, parts):
    """The open ends of a part."""
    size, w = p["size"], v(p["width_dir"])
    if p["type"] in ("straight", "transition"):
        a, b = v(p["start"]), v(p["end"])
        d = (b - a) / np.linalg.norm(b - a)
        j = cat["ends"]["straight"] if p["type"] == "straight" else cat["transition"]["ends"]
        return [End(a, -d, size, w, j[0], p["id"]), End(b, d, p.get("size2", size), w, j[1], p["id"])]
    if p["type"] == "elbow":
        d, e = v(p["from_dir"]), v(p["to_dir"])
        a, b, joins, _, _ = elbow_ends(p, cat["elbows"][p["part"]])
        return [End(a, -d, size, w, joins[0], p["id"]), End(b, e, size, turn_width(w, d, e), joins[1], p["id"])]
    if p["type"] == "tap":
        return [End(v(p["at"]) + v(p["dir"]) * tap_reach(p, cat, parts[p["host"]]), p["dir"], size, w, cat["tap"]["ends"][0], p["id"])]
    d, e, c, j = v(p["from_dir"]), v(p["dir"]), cat["tee"], cat["tee"]["ends"]
    run, br = tee_reach(p, c)
    at = v(p["at"])
    return [End(at - d * run, -d, size, w, j[0], p["id"]), End(at + d * run, d, size, w, j[1], p["id"]),
            End(at + e * br, e, p["branch_size"], p["branch_width_dir"], j[2], p["id"])]


def across(size, width_dir, direction):
    """Size of a section measured along a direction square to the duct."""
    return size[0] if abs(v(width_dir) @ v(direction)) > 0.5 else size[1]


def tap_reach(p, cat, host):
    return across(host["size"], host["width_dir"], p["dir"]) / 2 + cat["tap"]["collar_m"]


def tee_reach(p, c):
    return across(p["branch_size"], p["branch_width_dir"], p["from_dir"]) / 2 + c["edge_m"], across(p["size"], p["width_dir"], p["dir"]) / 2 + c["collar_m"]


def boxes(p, cat, parts, fine=False):
    """Oriented boxes that cover a part. A radius elbow gets eight that follow it closely (fine), or four that reach a little past it."""
    size, w = p["size"], v(p["width_dir"])
    if p["type"] == "straight":
        return [box_along(v(p["start"]), v(p["end"]), size, w)]
    if p["type"] == "transition":
        return [box_along(v(p["start"]), v(p["end"]), np.maximum(size, p["size2"]), w)]
    if p["type"] == "tap":
        host = parts[p["host"]]
        e = v(p["dir"])
        face = across(host["size"], host["width_dir"], e) / 2
        return [box_along(v(p["at"]) + e * face, v(p["at"]) + e * tap_reach(p, cat, host), size, w)]
    if p["type"] == "tee":
        a, b, c = ends(p, cat, parts)
        return [box_along(a.at, b.at, size, w), box_along(v(p["at"]), c.at, p["branch_size"], v(p["branch_width_dir"]))]
    entry = cat["elbows"][p["part"]]
    a, b, _, depth, t = elbow_ends(p, entry)
    d, e, at = v(p["from_dir"]), v(p["to_dir"]), v(p["at"])
    w2 = turn_width(w, d, e)
    if entry["form"] == "mitre":
        over = depth / 2 * math.tan(math.radians(entry["angle"]) / 2)
        return [box_along(a, at + d * over, size, w), box_along(at - e * over, b, size, w2)]
    # Radius elbow: short boxes along the arc.
    r, ang = entry["radius_ratio"] * depth, math.radians(entry["angle"])
    side = e - (e @ d) * d
    side = side / np.linalg.norm(side)
    tan = r * math.tan(ang / 2)
    centre = at - d * tan + side * r
    n = 8 if fine else 4
    pts = [centre + r * (math.sin(q) * d - math.cos(q) * side) for q in np.linspace(0, ang, n + 1)]
    bulge = 0 if fine else r * (1 - math.cos(ang / n / 2))       # by which the arc leaves its chord
    out = []
    for i, (p0, p1) in enumerate(zip(pts, pts[1:])):
        q = ang * (i + 0.5) / n
        t0 = math.cos(q) * d + math.sin(q) * side
        flat = abs(w @ side) > 0.5
        c, ax, half = box_along(p0, p1, size, turn_width(w, d, t0) if flat else w)
        out.append((c + (math.sin(q) * d - math.cos(q) * side) * bulge / 2, ax, half + np.array([0, bulge / 2, 0] if flat else [0, 0, bulge / 2])))
    if entry["neck_m"] > 0:
        out += [box_along(a, pts[0], size, w), box_along(pts[-1], b, size, w2)]
    return out


def overlap(a, b, gap=0.0):
    """Separating-axis test for two oriented boxes; gap widens the first one (a little too much at its corners)."""
    c, ax, h = a
    c2, ax2, h2 = b
    h = h + gap
    r = ax @ ax2.T
    ar = np.abs(r) + 1e-9
    t = ax @ (c2 - c)
    if (np.abs(t) >= h + ar @ h2 - 1e-6).any() or (np.abs(t @ r) >= h2 + h @ ar - 1e-6).any():
        return False
    for i in range(3):
        for j in range(3):
            n = np.cross(ax[i], ax2[j])
            m = np.linalg.norm(n)
            if m > 1e-6:
                n = n / m
                if abs((c2 - c) @ n) >= np.abs(ax @ n) @ h + np.abs(ax2 @ n) @ h2 - 1e-6:
                    return False
    return True


def aabb(lo, hi):
    lo, hi = v(lo), v(hi)
    return (lo + hi) / 2, np.eye(3), (hi - lo) / 2


def bounds(b):
    c, ax, h = b
    r = np.abs(ax.T) @ h
    return c - r, c + r
