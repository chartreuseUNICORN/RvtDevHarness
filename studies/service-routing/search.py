"""One run of duct or pipe, made only of catalogue parts, from a connection back to any port. Compiled inner loop.

A port is a stretch of line where the run may end: the source itself, or everywhere along a straight where a tap or tee fits.
Working back from the connection is much quicker than towards it, because the connection is the fixed and awkward end.

The search moves by whole parts. Bends sit on a set of coordinate lines that includes the coordinates of the connection and the ports,
except where two fittings join directly; then the position follows from the fittings. Collisions are tested on boxes, not cells.
"""
import numpy as np
from numba import njit

FLANGE, MALE, FEMALE = 0, 1, 2
JOIN = {"flange": FLANGE, "male": MALE, "female": FEMALE}
HARD, CROSS = 0, 1
CELL = 1.0
EPS = 1e-6


@njit(cache=True)
def _push(hk, hv, n, k, v):
    i = n
    while i > 0:
        p = (i - 1) >> 1
        if hk[p] <= k:
            break
        hk[i] = hk[p]
        hv[i] = hv[p]
        i = p
    hk[i] = k
    hv[i] = v
    return n + 1


@njit(cache=True)
def _pop(hk, hv, n):
    top = hv[0]
    n -= 1
    k, v = hk[n], hv[n]
    i = 0
    while True:
        c = 2 * i + 1
        if c >= n:
            break
        if c + 1 < n and hk[c + 1] < hk[c]:
            c += 1
        if hk[c] >= k:
            break
        hk[i] = hk[c]
        hv[i] = hv[c]
        i = c
    hk[i] = k
    hv[i] = v
    return top, n


@njit(cache=True)
def buckets(lo, hi, origin, nx, ny):
    """Boxes listed by 1 m plan cell."""
    count = np.zeros(nx * ny + 1, np.int64)
    n = len(lo)
    rng = np.empty((n, 4), np.int64)
    for i in range(n):
        rng[i, 0] = max(0, int((lo[i, 0] - origin[0]) / CELL))
        rng[i, 1] = min(nx - 1, int((hi[i, 0] - origin[0]) / CELL))
        rng[i, 2] = max(0, int((lo[i, 1] - origin[1]) / CELL))
        rng[i, 3] = min(ny - 1, int((hi[i, 1] - origin[1]) / CELL))
        for x in range(rng[i, 0], rng[i, 1] + 1):
            for y in range(rng[i, 2], rng[i, 3] + 1):
                count[x * ny + y + 1] += 1
    ptr = np.cumsum(count)
    at = ptr.copy()
    idx = np.empty(ptr[-1], np.int64)
    for i in range(n):
        for x in range(rng[i, 0], rng[i, 1] + 1):
            for y in range(rng[i, 2], rng[i, 3] + 1):
                idx[at[x * ny + y]] = i
                at[x * ny + y] += 1
    return ptr, idx


@njit(cache=True)
def price_box(l0, l1, l2, h0, h1, h2, axis, world):
    """Extra cost of putting a box here, or -1 if it cannot go. axis >= 0 marks a straight travelling along that axis."""
    lo, hi, kind, thin, price, olo, ohi, rate, ptr, idx, space, nx, ny, stamp = world
    if (l0 < space[0, 0] - EPS or l1 < space[0, 1] - EPS or l2 < space[0, 2] - EPS or
            h0 > space[1, 0] + EPS or h1 > space[1, 1] + EPS or h2 > space[1, 2] + EPS):
        return -1.0
    stamp[0] += 1
    mark = stamp[0]
    a0, a1 = max(0, int((l0 - space[0, 0]) / CELL)), min(nx - 1, int((h0 - space[0, 0]) / CELL))
    b0, b1 = max(0, int((l1 - space[0, 1]) / CELL)), min(ny - 1, int((h1 - space[0, 1]) / CELL))
    out = 0.0
    for x in range(a0, a1 + 1):
        for y in range(b0, b1 + 1):
            c = x * ny + y
            for t in range(ptr[c], ptr[c + 1]):
                i = idx[t]
                if stamp[i + 1] == mark:
                    continue
                stamp[i + 1] = mark
                if (l0 >= hi[i, 0] - EPS or h0 <= lo[i, 0] + EPS or l1 >= hi[i, 1] - EPS or h1 <= lo[i, 1] + EPS or
                        l2 >= hi[i, 2] - EPS or h2 <= lo[i, 2] + EPS):
                    continue
                if rate[i] > 0:                       # another service, or a place that keeps being fought over
                    if axis < 0:
                        out += 0.3 * rate[i] * max(min(h0, hi[i, 0]) - max(l0, lo[i, 0]), min(h1, hi[i, 1]) - max(l1, lo[i, 1]), min(h2, hi[i, 2]) - max(l2, lo[i, 2]))
                    else:
                        q0, q1 = (l0, h0) if axis == 0 else (l1, h1) if axis == 1 else (l2, h2)
                        out += rate[i] * (min(q1, hi[i, axis]) - max(q0, lo[i, axis]))
                    continue
                if kind[i] == HARD or axis != thin[i]:
                    return -1.0
                if axis != 0 and (l0 < olo[i, 0] - EPS or h0 > ohi[i, 0] + EPS):
                    return -1.0
                if axis != 1 and (l1 < olo[i, 1] - EPS or h1 > ohi[i, 1] + EPS):
                    return -1.0
                if axis != 2 and (l2 < olo[i, 2] - EPS or h2 > ohi[i, 2] + EPS):
                    return -1.0
                q0, q1 = (l0, h0) if axis == 0 else (l1, h1) if axis == 1 else (l2, h2)
                if q0 <= lo[i, axis] < q1:            # paid once, at the same face the field uses
                    out += price[i]
    return out


@njit(cache=True)
def _self_hit(cur, pos, entry, st, link, sizes, fit_box_ptr, fit_boxes, blo, bhi, bid):
    """Does the newest piece run into an earlier one that is not its neighbour? Pieces are listed newest first."""
    n, piece, c = 0, 0, cur
    end = pos[cur]
    new = 0
    while c >= 0 and n < 780:
        f = link[c, 1]
        if f >= 0:
            for b in range(fit_box_ptr[f], fit_box_ptr[f + 1]):
                for k in range(3):
                    blo[n, k] = entry[c, k] + fit_boxes[b, 0, k] + 0.005
                    bhi[n, k] = entry[c, k] + fit_boxes[b, 1, k] - 0.005
                bid[n] = piece
                n += 1
            piece += 1
            end = entry[c]
        par = link[c, 0]
        if par >= 0 and link[par, 1] != -1:
            length = 0.0
            for k in range(3):
                length += abs(end[k] - pos[par, k])
            if length > 1e-6:
                for k in range(3):
                    half = 0.0 if k == st[par, 0] // 2 else sizes[st[par, 2], 0] / 2 if k == st[par, 1] else sizes[st[par, 2], 1] / 2
                    blo[n, k] = min(end[k], pos[par, k]) - half + 0.005
                    bhi[n, k] = max(end[k], pos[par, k]) + half - 0.005
                bid[n] = piece
                n += 1
                piece += 1
            if new == 0:
                new = piece
        c = par
    for i in range(n):
        if bid[i] >= min(new, 2):
            break
        for j in range(i + 1, n):
            if bid[j] >= bid[i] + 2:
                if (blo[i, 0] < bhi[j, 0] and bhi[i, 0] > blo[j, 0] and blo[i, 1] < bhi[j, 1] and bhi[i, 1] > blo[j, 1] and
                        blo[i, 2] < bhi[j, 2] and bhi[i, 2] > blo[j, 2]):
                    return True
    return False


@njit(cache=True)
def _joins(a, b):
    return (a == FLANGE and b == FLANGE) or a + b == MALE + FEMALE


@njit(cache=True)
def field(world, ports, port_i, port_c, half, step, metre, bend, loose=False):
    """Cost still to go from every place and direction to the nearest port, for a thin line on a coarse grid.

    It knows the walls, their prices and the places in dispute, but not the fittings, so it is close to a lower bound."""
    lo, hi, kind, thin, price, olo, ohi, rate, _, _, space, _, _, _ = world
    n = np.empty(3, np.int64)
    for k in range(3):
        n[k] = max(1, int((space[1, k] - space[0, k]) / step[k] + 0.5))
    edge = np.zeros((3, n[0], n[1], n[2]), np.float32)      # extra cost from a cell to its next neighbour on each axis
    # A cell is judged by its middle. loose shuts it only when nothing anywhere in it could pass: slower to search, never wrongly shut.
    slack = half - 0.5 * step if loose else np.maximum(half - 0.5 * step, 0.0)
    r0, r1 = np.empty(3, np.int64), np.empty(3, np.int64)
    for i in range(len(lo)):
        for ax in range(3):
            soft = rate[i] > 0
            for k in range(3):
                a, b = lo[i, k] - (0 if k == ax else slack[k]), hi[i, k] + (0 if k == ax else slack[k])
                # Cells whose centre is inside; along the axis, edges that overlap.
                r0[k] = max(0, int(np.ceil((a - space[0, k]) / step[k] - 0.5 - (1 if k == ax else 0))))
                r1[k] = min(n[k] - 1, int(np.floor((b - space[0, k]) / step[k] - 0.5)))
            open_here = not soft and kind[i] == CROSS and thin[i] == ax
            for x in range(r0[0], r1[0] + 1):
                for y in range(r0[1], r1[1] + 1):
                    for z in range(r0[2], r1[2] + 1):
                        if soft:
                            edge[ax, x, y, z] += rate[i] * step[ax]
                        elif not open_here:
                            edge[ax, x, y, z] = np.inf
                        else:
                            c = (space[0, 0] + (x + 0.5) * step[0], space[0, 1] + (y + 0.5) * step[1], space[0, 2] + (z + 0.5) * step[2])
                            for k in range(3):
                                if k != ax and (c[k] < olo[i, k] + slack[k] or c[k] > ohi[i, k] - slack[k]):
                                    edge[ax, x, y, z] = np.inf
                            if c[ax] <= lo[i, ax] < c[ax] + step[ax]:
                                edge[ax, x, y, z] += price[i]
    out = np.full((n[0], n[1], n[2], 6), np.inf, np.float32)
    size = n[0] * n[1] * n[2] * 6
    room = size * 6 + len(ports) * 200
    hk, hv = np.empty(room), np.empty(room, np.int64)
    g, last = np.empty(3, np.int64), np.empty(3, np.int64)
    hn = 0
    for i in range(len(ports)):
        for k in range(3):
            g[k] = min(n[k] - 1, max(0, int((ports[i, 0, k] - space[0, k]) / step[k])))
            last[k] = min(n[k] - 1, max(0, int((ports[i, 1, k] - space[0, k]) / step[k])))
        for x in range(g[0], last[0] + 1):
            for y in range(g[1], last[1] + 1):
                for z in range(g[2], last[2] + 1):
                    c = port_c[i]
                    if c < out[x, y, z, port_i[i, 0]]:
                        out[x, y, z, port_i[i, 0]] = c
                        hn = _push(hk, hv, hn, c, ((x * n[1] + y) * n[2] + z) * 6 + port_i[i, 0])
    while hn > 0:
        top = hk[0]
        v, hn = _pop(hk, hv, hn)
        d = v % 6
        z = v // 6 % n[2]
        y = v // 6 // n[2] % n[1]
        x = v // 6 // n[2] // n[1]
        if top > out[x, y, z, d] + 1e-4:
            continue
        for e in range(6):
            if e // 2 != d // 2 and top + bend < out[x, y, z, e] - 1e-4:
                out[x, y, z, e] = top + bend
                hn = _push(hk, hv, hn, top + bend, v - d + e)
        ax, sg = d // 2, 1 - 2 * (d % 2)
        x1, y1, z1 = x - (sg if ax == 0 else 0), y - (sg if ax == 1 else 0), z - (sg if ax == 2 else 0)
        if x1 < 0 or y1 < 0 or z1 < 0 or x1 >= n[0] or y1 >= n[1] or z1 >= n[2]:
            continue
        c = edge[ax, min(x, x1), min(y, y1), min(z, z1)]
        t = top + c + metre * step[ax]
        if t < out[x1, y1, z1, d] - 1e-4:
            out[x1, y1, z1, d] = t
            hn = _push(hk, hv, hn, t, ((x1 * n[1] + y1) * n[2] + z1) * 6 + d)
    return out


@njit(cache=True)
def _ahead(p, d, s, metre, togo, step, space, ports, port_i, jog, resize):
    """The field's value here; infinite where no way on exists."""
    n = togo.shape
    c0 = min(n[0] - 1, max(0, int((p[0] - space[0, 0]) / step[0])))
    c1 = min(n[1] - 1, max(0, int((p[1] - space[0, 1]) / step[1])))
    c2 = min(n[2] - 1, max(0, int((p[2] - space[0, 2]) / step[2])))
    ax = d // 2
    c = c0 if ax == 0 else c1 if ax == 1 else c2
    extra = 0.0 if s == port_i[0, 2] else resize
    if jog > 0:
        # The first port is the source, one exact place: beside it is not on it, and the coarse field cannot tell. Getting there takes a jog.
        cell = (c0, c1, c2)
        for k in range(3):
            if k != ax and k != port_i[0, 0] // 2 and abs(p[k] - ports[0, 0, k]) > 1e-4 and cell[k] == int((ports[0, 0, k] - space[0, k]) / step[k]):
                extra += jog
    return extra + max(0.0, togo[c0, c1, c2, d] + metre * (space[0, ax] + (c + 0.5) * step[ax] - p[ax]) * (1 - 2 * (d % 2)))


@njit(cache=True)
def _index(line, n, value, sg):
    """First line at or beyond value when travelling in direction sg (value is measured that way too)."""
    a, b = 0, n
    if sg > 0:
        while a < b:
            c = (a + b) // 2
            if line[c] < value:
                a = c + 1
            else:
                b = c
        return a
    while a < b:
        c = (a + b) // 2
        if -line[c] >= value:
            a = c + 1
        else:
            b = c
    return a - 1


@njit(cache=True)
def run(world, sizes, metre, joinS, min_straight, fit_ptr, fit_new, fit_cost, fit_vec, fit_align, fit_box_ptr, fit_boxes,
        lines, nlines, start, start_s, ports, port_i, port_c, port_box, any_w, hmetre, weight, bin_m, limit, togo, step, jog, resize, tail):
    """A* over (position, direction, width axis, size, straight or not, how the open end joins)."""
    CAP = 1 << 21
    MASK = CAP * 2 - 1
    hkey = np.full(CAP * 2, -1, np.int64)
    hbest = np.empty(CAP * 2, np.float64)
    pos = np.empty((CAP, 3))
    entry = np.empty((CAP, 3))          # where the fitting of this node begins
    st = np.empty((CAP, 5), np.int32)   # direction, width axis, size, straight?, join
    link = np.empty((CAP, 2), np.int32)  # parent, fitting
    g = np.empty(CAP)
    heapk = np.empty(CAP * 2)
    heapv = np.empty(CAP * 2, np.int64)
    n, hn, popped = 0, 0, 0
    nearest, nearest_left = 0, np.inf
    blo, bhi, bid = np.empty((800, 3)), np.empty((800, 3)), np.empty(800, np.int64)
    q, a = np.empty(3), np.empty(3)
    space = world[10]

    def_key = np.int64(0)
    pos[0] = start
    entry[0] = start
    st[0] = start_s
    link[0, 0], link[0, 1] = -1, -2
    g[0] = 0.0
    hn = _push(heapk, heapv, hn, 0.0, 0)
    n = 1
    while hn > 0:
        cur, hn = _pop(heapk, heapv, hn)
        d, w, s, straight, join = st[cur]
        p = pos[cur]
        if straight == 2:
            if _self_hit(cur, pos, entry, st, link, sizes, fit_box_ptr, fit_boxes, blo, bhi, bid):
                continue
            m, c = 0, cur
            while c >= 0:
                m += 1
                c = link[c, 0]
            out_pos, out_entry = np.empty((m, 3)), np.empty((m, 3))
            out_st, out_fit = np.empty((m, 5), np.int32), np.empty(m, np.float64)
            c = cur
            for i in range(m - 1, -1, -1):
                out_pos[i] = pos[c]
                out_entry[i] = entry[c]
                out_st[i] = st[c]
                out_fit[i] = link[c, 1]
                c = link[c, 0]
            return g[cur], popped, out_pos, out_entry, out_st, out_fit
        key = def_key
        for k in range(3):
            # A place on a line is never dropped for a cheaper one just beside it.
            i = _index(lines[k], nlines[k], p[k] - 1e-5, 1)
            key = (key * 4096 + int((p[k] - space[0, k]) / bin_m + 0.5)) * 2 + (i < nlines[k] and lines[k, i] < p[k] + 1e-5)
        key = ((((key * 6 + d) * 3 + w) * 4 + s) * 2 + straight) * 3 + join
        h = (key * 0x9E3779B97F4A7C1) >> 20 & MASK
        while hkey[h] != -1 and hkey[h] != key:
            h = (h + 1) & MASK
        if hkey[h] == key and hbest[h] < g[cur] + 1e-9:
            continue

        if link[cur, 0] >= 0 and _self_hit(cur, pos, entry, st, link, sizes, fit_box_ptr, fit_boxes, blo, bhi, bid):
            continue
        hkey[h] = key
        hbest[h] = g[cur]
        if s == 0 and port_i[0, 2] > 0 and abs(p[0] - start[0]) + abs(p[1] - start[1]) + abs(p[2] - start[2]) > tail:
            continue                        # the connection's own size may only run this far before it widens to the main's
        popped += 1
        left = _ahead(p, d, s, hmetre, togo, step, space, ports, port_i, jog, resize)
        if left < nearest_left:
            nearest, nearest_left = cur, left
        if popped > limit or n > CAP - 600 or hn > 2 * CAP - 1000:
            break
        ax, sg = d // 2, 1 - 2 * (d % 2)
        half = np.empty(3)
        for k in range(3):
            half[k] = 0.0 if k == ax else sizes[s, 0] / 2 if k == w else sizes[s, 1] / 2

        # Arrive at a port.
        for t in range(len(ports)):
            if port_i[t, 0] != d or port_i[t, 2] != s or (port_i[t, 1] != w and not any_w):
                continue
            near = True
            for k in range(3):
                if k != ax and (p[k] < ports[t, 0, k] - 1e-5 or p[k] > ports[t, 1, k] + 1e-5):
                    near = False
                    break
            fwd = (ports[t, 0, ax] - p[ax]) * sg
            if not near or fwd < -1e-5:
                continue
            for k in range(3):
                a[k] = p[k]
            a[ax] = ports[t, 0, ax]
            if fwd < 1e-5:
                if not _joins(joinS if straight == 1 else join, port_i[t, 3]):
                    continue
                extra = 0.0
            else:
                if not _joins(joinS, port_i[t, 3]) or (straight == 0 and (fwd < min_straight - 1e-9 or not _joins(join, joinS))):
                    continue
                extra = price_box(min(p[0], a[0]) - half[0], min(p[1], a[1]) - half[1], min(p[2], a[2]) - half[2],
                                  max(p[0], a[0]) + half[0], max(p[1], a[1]) + half[1], max(p[2], a[2]) + half[2], ax, world)
                if extra < 0:
                    continue
                extra += fwd * metre[s]
            if port_i[t, 4]:
                e = price_box(a[0] + port_box[t, 0, 0], a[1] + port_box[t, 0, 1], a[2] + port_box[t, 0, 2],
                              a[0] + port_box[t, 1, 0], a[1] + port_box[t, 1, 1], a[2] + port_box[t, 1, 2], -1, world)
                if e < 0:
                    continue
                extra += e
            pos[n] = a
            entry[n] = a
            st[n, 0], st[n, 1], st[n, 2], st[n, 3], st[n, 4] = d, w, s, 2, join
            link[n, 0] = cur
            link[n, 1] = -2 - t
            g[n] = g[cur] + extra + port_c[t]
            hn = _push(heapk, heapv, hn, g[n], n)
            n += 1

        # Next stop on this straight, if one may start or go on here.
        may = straight == 1 or _joins(join, joinS)
        first = p[ax] * sg + (EPS * 10 if straight == 1 else min_straight - 1e-9)
        nxt = np.inf
        if may:
            i = _index(lines[ax], nlines[ax], first, sg)
            if 0 <= i < nlines[ax]:
                nxt = lines[ax, i] * sg
            if nxt < np.inf:
                for k in range(3):
                    q[k] = p[k]
                q[ax] = nxt * sg
                extra = price_box(min(p[0], q[0]) - half[0], min(p[1], q[1]) - half[1], min(p[2], q[2]) - half[2],
                                  max(p[0], q[0]) + half[0], max(p[1], q[1]) + half[1], max(p[2], q[2]) + half[2], ax, world)
                if extra >= 0:
                    pos[n] = q
                    entry[n] = q
                    st[n, 0], st[n, 1], st[n, 2], st[n, 3], st[n, 4] = d, w, s, 1, joinS
                    link[n, 0] = cur
                    link[n, 1] = -1
                    g[n] = g[cur] + extra + abs(q[ax] - p[ax]) * metre[s]
                    ahead = _ahead(q, d, s, hmetre, togo, step, space, ports, port_i, jog, resize)
                    if ahead < np.inf:
                        hn = _push(heapk, heapv, hn, g[n] + weight * ahead, n)
                        n += 1

        # Fittings: straight on, or after a piece of straight that puts the bend on a line.
        row = (s * 6 + d) * 3 + w
        begin = p[ax] * sg + (0.0 if straight == 1 else min_straight)
        for f in range(fit_ptr[row], fit_ptr[row + 1]):
            i = _index(lines[ax], nlines[ax], begin - 1e-9 + fit_align[f], sg)
            direct = True
            while True:
                if direct:
                    direct = False
                    if straight == 1 or not _joins(join, fit_new[f, 3]):
                        continue
                    at = p[ax] * sg
                else:
                    if not may or not _joins(joinS, fit_new[f, 3]) or i < 0 or i >= nlines[ax]:
                        break
                    at = lines[ax, i] * sg - fit_align[f]
                    i += sg
                    if at >= nxt - 1e-9:
                        break
                for k in range(3):
                    a[k] = p[k]
                a[ax] = at * sg
                extra = 0.0
                if at - p[ax] * sg > 1e-9:
                    extra = price_box(min(p[0], a[0]) - half[0], min(p[1], a[1]) - half[1], min(p[2], a[2]) - half[2],
                                      max(p[0], a[0]) + half[0], max(p[1], a[1]) + half[1], max(p[2], a[2]) + half[2], ax, world)
                    if extra < 0:
                        continue
                    extra += (at - p[ax] * sg) * metre[s]
                for b in range(fit_box_ptr[f], fit_box_ptr[f + 1]):
                    e = price_box(a[0] + fit_boxes[b, 0, 0], a[1] + fit_boxes[b, 0, 1], a[2] + fit_boxes[b, 0, 2],
                                  a[0] + fit_boxes[b, 1, 0], a[1] + fit_boxes[b, 1, 1], a[2] + fit_boxes[b, 1, 2], -1, world)
                    if e < 0:
                        extra = -1.0
                        break
                    extra += e
                if extra < 0:
                    continue
                for k in range(3):
                    pos[n, k] = a[k] + fit_vec[f, k]
                    entry[n, k] = a[k]
                st[n, 0], st[n, 1], st[n, 2], st[n, 3], st[n, 4] = fit_new[f, 0], fit_new[f, 1], fit_new[f, 2], 0, fit_new[f, 4]
                link[n, 0] = cur
                link[n, 1] = f
                g[n] = g[cur] + extra + fit_cost[f]
                ahead = _ahead(pos[n], st[n, 0], st[n, 2], hmetre, togo, step, space, ports, port_i, jog, resize)
                if ahead == np.inf:
                    continue
                hn = _push(heapk, heapv, hn, g[n] + weight * ahead, n)
                n += 1
                if n > CAP - 600:
                    break
            if n > CAP - 600:
                break
    # No way found: how far it came, to say where it is stuck.
    return -1.0, popped, pos[nearest:nearest + 1].copy(), entry[nearest:nearest + 1].copy(), st[nearest:nearest + 1].copy(), np.array([nearest_left])
