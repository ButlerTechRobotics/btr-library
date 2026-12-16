#!/usr/bin/env python3
"""Measure a BTR Blockout layout (.json) in every saved pose, the way Blockout itself does.

    python blockout_check.py <layout.json>          a readable report
    python blockout_check.py <layout.json> --json   the same numbers as JSON

For each pose (and the layout as saved): robot height, extension past the frame (front/back in the side view,
left/right from each part's lat and wid), which parts break the rules, and where every arm tip and game piece is.
Follows BTR Blockout's index.html (worldM, elevBodies, sidePts, topRect, computeChecks): side view, inches,
x forward from the robot's centre, y up from the carpet. Four-bar linkages aren't modelled (reported, skipped).
Standard library only.
"""
import json
import math
import sys

# ---------------------------------------------------------------- 2D affine, as Blockout's M
I = (1, 0, 0, 1, 0, 0)


def T(x, y):
    return (1, 0, 0, 1, x, y)


def R(dg):
    r = math.radians(dg)
    c, s = math.cos(r), math.sin(r)
    return (c, s, -s, c, 0, 0)


def mul(m, n):
    a, b, c, d, e, f = m
    A, B, C, D, E, F = n
    return (a * A + c * B, b * A + d * B, a * C + c * D, b * C + d * D, a * E + c * F + e, b * E + d * F + f)


def ap(m, x, y):
    a, b, c, d, e, f = m
    return (a * x + c * y + e, b * x + d * y + f)


def ang(m):
    return math.degrees(math.atan2(m[1], m[0]))


def clamp(v, a, b):
    return min(b, max(a, v))


MARKERS = ("refline", "target", "text", "field")


class Layout:
    def __init__(self, doc):
        self.doc = doc
        self.items = doc.get("items", [])
        self.by = {it["id"]: it for it in self.items}
        self.robot = doc.get("robot", {})
        self.rules = doc.get("rules", {})
        self.ov = {}

    # ------------------------------------------------------------ joints
    def elev_caps(self, it):
        n = max(1, int(it.get("stages", 1)))
        h = it.get("h", 30)
        ovl = clamp(4 if it.get("overlap") is None else it["overlap"], 0, h)
        caps = [max(0, h - ovl) for _ in range(1, n)]
        if it.get("carriage"):
            caps.append(max(0, h - min(it.get("carH", 8) or 8, h)))
        return caps

    def elev_travel(self, it):
        nat = sum(self.elev_caps(it))
        return clamp(it.get("maxTravel", 0) or 0, 0, nat) if it.get("limitLift") else nat

    def limits(self, it):
        if it["type"] in ("arm", "linkage"):
            return it.get("min", -180), it.get("max", 180)
        return min(it.get("minExt", 0) or 0, self.elev_travel(it)), self.elev_travel(it)

    def jget(self, it):
        if it["id"] in self.ov:
            lo, hi = self.limits(it)
            return clamp(self.ov[it["id"]], min(lo, hi), max(lo, hi))
        return it.get("angle", 0) if it["type"] in ("arm", "linkage") else it.get("ext", 0)

    # ------------------------------------------------------------ transforms (worldM and friends)
    def is_robot_part(self, it):
        return it["type"] not in MARKERS and not (it["type"] == "piece" and not it.get("parent"))

    def root(self, it):
        if not self.is_robot_part(it):
            return I
        return T(self.robot.get("offX", 0) or 0, 0)

    def out_extra(self, it):
        if it["type"] == "elevator":
            return T(0, self.jget(it))
        return I

    def parent_out(self, it):
        p = self.by.get(it.get("parent"))
        return mul(self.world(p), self.out_extra(p)) if p else self.root(it)

    def follow(self, it):
        return (it.get("follow") or "rigid") if self.by.get(it.get("parent")) else "rigid"

    def own_rot(self, it):
        if it["type"] == "arm":
            return (it.get("zero", 0) or 0) + (-1 if it.get("dir") == -1 else 1) * self.jget(it)
        return it.get("rot", 0) or 0

    def base_rot(self, it):
        return ang(self.parent_out(it)) if self.follow(it) == "rigid" else 0

    def origin(self, it):
        f = self.follow(it)
        if f == "rigid":
            return ap(self.parent_out(it), it.get("x", 0), it.get("y", 0))
        a = ap(self.parent_out(it), it.get("ax", 0) or 0, it.get("ay", 0) or 0)
        if f == "move":
            return (a[0] + it.get("x", 0), a[1] + it.get("y", 0))
        t = math.radians(it.get("slideAngle", 0) or 0)
        u, v = (math.cos(t), math.sin(t)), (-math.sin(t), math.cos(t))
        al = a[0] * u[0] + a[1] * u[1] + it.get("x", 0)
        if it.get("slideLimit"):
            lo, hi = sorted((it.get("slideMin", 0), it.get("slideMax", 0)))
            al = clamp(al, lo, hi)
        return (u[0] * al + v[0] * it.get("y", 0), u[1] * al + v[1] * it.get("y", 0))

    def world(self, it):
        o = self.origin(it)
        return mul(T(*o), R(self.base_rot(it) + self.own_rot(it)))

    # ------------------------------------------------------------ shapes
    def elev_bodies(self, it):
        n = max(1, int(it.get("stages", 1)))
        caps = self.elev_caps(it)
        tot = sum(caps)
        e = clamp(self.jget(it), 0, tot)
        m = len(caps)
        off, c_off, rel = [0.0] * n, None, [0.0] * m
        if it.get("rig") == "continuous":
            rem = e
            for k in range(m - 1, -1, -1):
                rel[k] = min(rem, caps[k])
                rem -= rel[k]
        else:
            for k in range(m):
                rel[k] = e * caps[k] / tot if tot else 0
        acc = 0
        for k in range(m):
            acc += rel[k]
            if k < n - 1:
                off[k + 1] = acc
            else:
                c_off = acc
        if it.get("carriage") and m == 0:
            c_off = 0
        return off, c_off, n

    def shapes(self, it):
        t = it["type"]
        if t == "box":
            return [("rect", 0, 0, it["w"], it["h"])]
        if t in ("circle", "piece"):
            return [("circ", 0, 0, it["d"] / 2)]
        if t == "arm":
            th = it.get("thick", 2)
            return [("rect", -th / 2, -th / 2, it["length"] + th / 2, th)]
        if t == "elevator":
            off, c_off, n = self.elev_bodies(it)
            out = []
            for i in range(n):
                wi = max(0.5, it.get("w", 3) - i * 0.8)
                out.append(("rect", -wi / 2, off[i], wi, it.get("h", 30)))
            if c_off is not None:
                wc = max(0.5, it.get("w", 3) - n * 0.8)
                out.append(("rect", -wc / 2, c_off, wc, it.get("carH", 8) or 8))
            return out
        if t == "motor":
            if it.get("orient") == "end":
                return [("circ", 0, 0, it["d"] / 2)]
            return [("rect", 0, -it["d"] / 2, it["len"], it["d"])]
        return []

    def side_pts(self, it):
        m = self.world(it)
        pts = []
        for s in self.shapes(it):
            if s[0] == "rect":
                _, x, y, w, h = s
                pts += [ap(m, px, py) for px, py in ((x, y), (x + w, y), (x + w, y + h), (x, y + h))]
            else:
                _, x, y, r = s
                cx, cy = ap(m, x, y)
                pts += [(cx - r, cy), (cx + r, cy), (cx, cy - r), (cx, cy + r)]
        return pts

    def counts(self, it):
        return (not it.get("hidden") and not it.get("guide") and it["type"] not in MARKERS
                and not (it["type"] == "piece" and not it.get("parent")) and it.get("view", "side") == "side")

    def wid(self, it):
        if it["type"] == "piece":
            return it["d"]
        if it.get("wid") is not None:
            return it["wid"]
        return {"arm": it.get("thick", 2), "elevator": 10, "linkage": 2, "motor": it.get("len", 3) if it.get("orient") == "end" else it.get("d", 2)}.get(it["type"], 2)

    # ------------------------------------------------------------ computeChecks
    def checks(self):
        r = self.robot
        L, Wd = r.get("length", 27) / 2, r.get("width", 27) / 2
        off_x = r.get("offX", 0) or 0
        perim = 2 * (r.get("length", 27) + r.get("width", 27))
        base_h = max(r.get("railBottom", 1.63) + r.get("railH", 2), r.get("bumperBottom", 2) + r.get("bumperH", 4.25), r.get("wheelD", 4))
        ext, side, height, ext_lat, side_lat = 0.0, "", base_h, 0.0, ""
        bad_ext, bad_h = set(), set()
        e_max, h_max = self.rules.get("extension", 0), self.rules.get("height", 0)
        for it in self.items:
            if not self.counts(it):
                continue
            if it["type"] == "linkage":
                continue
            pts = self.side_pts(it)
            for x, y in pts:
                px = x - off_x
                for v, s in ((px - L, "front"), (-L - px, "back")):
                    if v > ext:
                        ext, side = v, s
                    if v > e_max + 1e-6:
                        bad_ext.add(it.get("label") or it["id"])
                if y > height:
                    height = y
                if h_max > 0 and y > h_max + 1e-6:
                    bad_h.add(it.get("label") or it["id"])
            lat, w = it.get("lat", 0) or 0, self.wid(it)
            for v, s in ((lat + w / 2 - Wd, "left"), (-Wd - (lat - w / 2), "right")):
                if v > ext_lat:
                    ext_lat, side_lat = v, s
                if v > e_max + 1e-6:
                    bad_ext.add(it.get("label") or it["id"])
        return {"perimeter": perim, "extension": ext, "extension_side": side, "extension_sides_lr": ext_lat,
                "extension_lr_side": side_lat, "height": height, "over_extension": sorted(bad_ext), "over_height": sorted(bad_h)}

    def points(self):
        out = {}
        for it in self.items:
            if it.get("hidden"):
                continue
            name = it.get("label") or it["id"]
            if it["type"] == "arm":
                x, y = ap(self.world(it), it["length"], 0)
                out[name + " tip"] = (x, y)
            elif it["type"] == "piece" and it.get("parent"):
                out[name + " centre"] = ap(self.world(it), 0, 0)
            elif it["type"] == "elevator":
                top = max(y for _, y in self.side_pts(it))
                out[name + " top"] = (None, top)
        return out


def measure(doc):
    lay = Layout(doc)
    poses = [("as saved", {})] + [(p.get("name", p.get("id")), p.get("joints", {})) for p in doc.get("poses", [])]
    res = {"rules": lay.rules, "frame": [lay.robot.get("length", 27), lay.robot.get("width", 27)], "poses": [],
           "skipped": sorted({it.get("label") or it["id"] for it in lay.items if it["type"] == "linkage"})}
    for name, joints in poses:
        lay.ov = dict(joints)
        c = lay.checks()
        c["pose"] = name
        c["points"] = {k: [None if v is None else round(v, 2) for v in p] for k, p in lay.points().items()}
        res["poses"].append(c)
    return res


def report(res):
    ru = res["rules"]
    lines = [f"Frame {res['frame'][0]} x {res['frame'][1]} in, perimeter {res['poses'][0]['perimeter']:.1f} / {ru.get('perimeter', '?')} in",
             f"Rules: extension {ru.get('extension', '?')} in, max height {ru.get('height') or 'none'}, start height {ru.get('startHeight', '?')} in ({ru.get('season', '?')})"]
    for p in res["poses"]:
        flags = []
        if p["over_extension"]:
            flags.append("OVER EXTENSION: " + ", ".join(p["over_extension"]))
        if p["over_height"]:
            flags.append("OVER HEIGHT: " + ", ".join(p["over_height"]))
        starting = p["pose"] == "as saved" or any(w in p["pose"].lower() for w in ("stow", "start"))
        if starting and (ru.get("startHeight") or 0) > 0 and p["height"] > ru["startHeight"] + 1e-6:
            flags.append(f"OVER START HEIGHT ({ru['startHeight']} in)")
        lines.append(f"\n{p['pose']}: height {p['height']:.2f} in, extension {p['extension']:.2f} in {p['extension_side']}"
                     + (f", sides {p['extension_sides_lr']:.2f} in {p['extension_lr_side']}" if p["extension_sides_lr"] > 0.005 else "")
                     + ("  " + "; ".join(flags) if flags else ""))
        for k, (x, y) in p["points"].items():
            lines.append(f"  {k}: " + (f"y {y:.2f}" if x is None else f"({x:.2f}, {y:.2f})"))
    if res["skipped"]:
        lines.append("\nNot measured (four-bar linkages): " + ", ".join(res["skipped"]))
    return "\n".join(lines)


if __name__ == "__main__":
    if len(sys.argv) < 2:
        print(__doc__)
        sys.exit(2)
    with open(sys.argv[1], encoding="utf-8") as f:
        result = measure(json.load(f))
    print(json.dumps(result, indent=2) if "--json" in sys.argv else report(result))
