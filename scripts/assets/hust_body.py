"""A-pose cage in metres. Each branch extrudes the boundary of an opening in its parent.
The visible garment surface replaces hidden skin; even the turned seams share vertices.
"""

from math import copysign, cos, exp, pi, sin, tau

from hust_uniform import swatch
from mathutils import Vector

SIDES = [(1, "Left"), (-1, "Right")]
ROOT = Vector((0, 0, 0.918))


def skeleton():
    yield "Hips", None, ROOT, (0, 0, 1.035)
    yield "Spine", "Hips", (0, 0, 1.035), (0, 0, 1.15)
    yield "Spine1", "Spine", (0, 0, 1.15), (0, 0, 1.27)
    yield "Spine2", "Spine1", (0, 0, 1.27), (0, 0.006, 1.437)
    yield "Neck", "Spine2", (0, 0.006, 1.437), (0, 0.006, 1.51)
    yield "Head", "Neck", (0, 0.006, 1.51), (0, 0, 1.716)
    for s, n in SIDES:
        sh, el, wr, tip = [arm_point(s, t) for t in (0, 0.289, 0.545, 0.712)]
        yield n + "Shoulder", "Spine2", (0.027 * s, 0.006, 1.403), sh
        yield n + "Arm", n + "Shoulder", sh, el
        yield n + "ForeArm", n + "Arm", el, wr
        yield n + "Hand", n + "ForeArm", wr, tip
        hip, knee, ankle, toe = (
            (0.091 * s, 0, 0.918),
            (0.099 * s, -0.013, 0.509),
            (0.104 * s, 0.010, 0.102),
            (0.104 * s, -0.123, 0.041),
        )
        yield n + "UpLeg", "Hips", hip, knee
        yield n + "Leg", n + "UpLeg", knee, ankle
        yield n + "Foot", n + "Leg", ankle, toe
        yield n + "ToeBase", n + "Foot", toe, (0.104 * s, -0.188, 0.038)


def arm_point(s, t):
    return Vector((s * (0.185 + t * 0.707107), 0.006 - 0.14 * max(0, t - 0.289), 1.377 - t * 0.707107))


def blend(a, b, x):
    t = max(0, min(1, x))
    t = t * t * (3 - 2 * t)
    return {a: 1 - t, b: t}


class Cage:
    def __init__(self):
        self.verts, self.weights, self.faces, self.regions, self.uvs = [], [], [], [], []

    def v(self, p, w):
        self.verts.append(Vector(p))
        self.weights.append({w: 1.0} if isinstance(w, str) else w)
        return len(self.verts) - 1

    def f(self, face, mat, uv=None):
        self.faces.append(tuple(face))
        self.regions.append(mat)
        if uv is None:
            x, y = swatch(mat)
            uv = [
                (x + 23 * sin(tau * i / len(face)), y + 23 * cos(tau * i / len(face)))
                for i in range(len(face))
            ]
        self.uvs.append(uv)

    def bridge(self, a, b, mat, skip=()):
        assert len(a) == len(b)
        for i in range(len(a)):
            if i in skip:
                continue
            j = (i + 1) % len(a)
            self.f([a[i], a[j], b[j], b[i]], mat(i) if callable(mat) else mat)

    def cap(self, ring, mat, w):
        c = self.v(sum((self.verts[k] for k in ring), Vector()) / len(ring), w)
        for i, k in enumerate(ring):
            self.f([ring[i - 1], k, c], mat)


def trunk(m):
    # A tucked return under the hem gives a shadow line without coincident cloth shells.
    rows = [
        (0.844, 0.182, 0.119, "Track"),
        (0.883, 0.181, 0.116, "Track"),
        (0.920, 0.175, 0.110, "Track"),
        (0.937, 0.171, 0.105, "Track"),
        (0.938, 0.179, 0.118, "Rib"),
        (0.926, 0.186, 0.122, "Rib"),
        (0.928, 0.188, 0.123, "Rib"),
        (0.942, 0.187, 0.122, "Rib"),
        (0.944, 0.186, 0.121, "Thread"),
        (0.951, 0.184, 0.120, "Jersey"),
        (0.976, 0.176, 0.116, "Jersey"),
        (0.994, 0.178, 0.120, "Jersey"),
        (1.012, 0.171, 0.112, "Jersey"),
        (1.051, 0.163, 0.106, "Jersey"),
        (1.069, 0.166, 0.110, "Jersey"),
        (1.079, 0.166, 0.109, "Jersey"),
        (1.118, 0.163, 0.106, "Jersey"),
        (1.181, 0.173, 0.115, "Jersey"),
        (1.243, 0.185, 0.122, "Jersey"),
        (1.267, 0.191, 0.123, "Jersey"),
        (1.302, 0.196, 0.126, "Jersey"),
        (1.350, 0.2, 0.121, "Jersey"),
        (1.397, 0.198, 0.110, "Jersey"),
        (1.427, 0.180, 0.094, "Jersey"),
        (1.439, 0.122, 0.079, "Jersey"),
        (1.451, 0.084, 0.070, "Jersey"),
        (1.454, 0.081, 0.069, "Rib"),
        (1.46, 0.070, 0.061, "Rib"),
        (1.463, 0.067, 0.059, "Rib"),
        (1.461, 0.062, 0.055, "Rib"),
        (1.457, 0.060, 0.054, "Skin"),
        (1.476, 0.055, 0.053, "Skin"),
        (1.50, 0.052, 0.051, "Skin"),
    ]
    rings = []
    for k, (z, rx, ry, mat) in enumerate(rows):
        ring = []
        for i in range(32):
            a = tau * i / 32
            x = sin(a)
            y = -cos(a)
            if k < 2:
                # The outside seam turns with the upper leg, the centre seam stays at the pelvis.
                w = blend(
                    "Hips",
                    ("Left" if x > 0 else "Right") + "UpLeg",
                    (0.46 if k == 0 else 0.18) * min(1, abs(x) * 2.6),
                )
            elif z < 1.085:
                w = blend("Hips", "Spine", (z - 0.931) / 0.154)
            elif z < 1.193:
                w = blend("Spine", "Spine1", (z - 1.085) / 0.108)
            elif z < 1.33:
                w = blend("Spine1", "Spine2", (z - 1.193) / 0.106)
            elif z < 1.451:
                w = blend("Spine2", ("Left" if x > 0 else "Right") + "Shoulder", abs(x) * rx * 4.3 - 0.12)
            elif k <= 30:
                w = {"Spine2": 0.55, "Neck": 0.45}
            elif k == 31:
                w = {"Spine2": 0.32, "Neck": 0.68}
            else:
                w = {"Neck": 0.88, "Head": 0.12}
            fold = exp(-(((z - 1.004) / 0.1) ** 2))
            dr = fold * (0.005 * sin(5 * a + z * 16) + 0.003 * cos(8 * a - z * 32))
            # Two bias folds break up the vertical silhouette below the ribcage.
            dr += 0.006 * exp(-(((z - 1.028 - 0.029 * x) / 0.012) ** 2)) * max(0, -y)
            dr -= 0.005 * exp(-(((z - 1.069 + 0.024 * x) / 0.009) ** 2)) * max(0, y)
            if 17 <= k <= 21:
                dr -= abs(x) ** 6 * (0.004, 0.018, 0.031, 0.019, 0.007)[k - 17]
            dz = fold * (0.012 * x * sin(z * 28) + 0.008 * cos(3 * a + z * 9))
            if k in (19, 20, 21, 22, 23):
                dz -= abs(x) ** 5 * [0.014, 0.007, 0, 0.003, 0.009][k - 19]
            if 22 <= k <= 30:
                dz -= max(0, -y) ** 3 * (
                    0.005 if k == 22 else 0.014 if k == 23 else 0.020 if k == 24 else 0.023
                )
            if k == 0:
                dz -= 0.023 * y * y
            if k < 3:
                dr -= 0.009 * max(0, -y) ** 2
            if 22 <= k <= 30:
                dz += 0.005 * (k - 21) / 9
            if k == 31:
                dz += 0.005
            cy = 0.006 if z > 1.35 else 0.008 if k < 2 else 0.001
            ring.append(m.v(((rx + dr) * x, cy + (ry + dr) * y, z + dz), w))
        if k:
            for i in range(32):
                if 20 <= k <= 23 and (5 <= i < 11 or 21 <= i < 27):
                    continue
                j = (i + 1) % 32
                face = [rings[-1][i], rings[-1][j], ring[j], ring[i]]
                material = mat
                uv = None
                if mat == "Jersey" and 16 <= k <= 23:
                    # One orthographic UV island per print, no projecting through the garment.
                    back = 8 <= i < 24
                    uv = [
                        (
                            1024 + (-1 if back else 1) * 4400 * m.verts[p].x,
                            min(
                                800 if back else 1580,
                                max(
                                    50 if back else 850,
                                    (443 if back else 1240) + (1.329 - m.verts[p].z) * 4400,
                                ),
                            ),
                        )
                        for p in face
                    ]
                if 9 <= k <= 19 and i in (7, 24):
                    material = "Tape"
                    uv = None
                if k <= 3 and i in (7, 8, 23, 24):
                    material = "Tape"
                m.f(face, material, uv)
        rings.append(ring)
    # Front and back share a short gusset. The loops now turn down the two thighs.
    gusset = [m.v((0, y, z), "Hips") for y, z in [(0.069, 0.795), (0.005, 0.781), (-0.053, 0.795)]]
    for s, n in SIDES:
        hip = [rings[0][s * i % 32] for i in range(17)] + gusset
        leg(m, hip, s, n)
        perimeter = (
            [(21, 5), (22, 5)]
            + [(23, i) for i in range(5, 12)]
            + [(22, 11), (21, 11), (20, 11)]
            + [(19, i) for i in range(11, 4, -1)]
            + [(20, 5)]
        )
        sleeve = [rings[k][s * i % 32] for k, i in perimeter]
        arm(m, sleeve, s, n)
    return rings[-1]


def arm(m, edge, s, n):
    arm, fore, hand = n + "Arm", n + "ForeArm", n + "Hand"
    u = Vector((0.707107 * s, 0, 0.707107))
    y = Vector((0, 1, 0))
    # Shoulder, rolled sleeve edge, bicep, supporting elbow loops, forearm and wrist.
    for t, r, d, mat in [
        (0.022, 0.075, 0.082, "Jersey"),
        (0.058, 0.078, 0.081, "Jersey"),
        (0.104, 0.072, 0.073, "Jersey"),
        (0.164, 0.072, 0.071, "Jersey"),
        (0.167, 0.073, 0.072, "Thread"),
        (0.181, 0.072, 0.071, "Rib"),
        (0.184, 0.071, 0.070, "Rib"),
        (0.183, 0.054, 0.052, "Rib"),
        (0.191, 0.053, 0.051, "Skin"),
        (0.233, 0.048, 0.047, "Skin"),
        (0.265, 0.043, 0.042, "Skin"),
        (0.28, 0.042, 0.040, "Skin"),
        (0.289, 0.042, 0.040, "Skin"),
        (0.302, 0.042, 0.039, "Skin"),
        (0.319, 0.045, 0.042, "Skin"),
        (0.362, 0.048, 0.045, "Skin"),
        (0.397, 0.045, 0.042, "Skin"),
        (0.469, 0.035, 0.034, "Skin"),
        (0.517, 0.026, 0.030, "Skin"),
        (0.545, 0.024, 0.028, "Skin"),
    ]:
        if t < 0.12:
            w = blend(n + "Shoulder", arm, (t + 0.013) / 0.17)
        elif t < 0.45:
            w = blend(arm, fore, (t - 0.188) / 0.202)
        else:
            w = blend(fore, hand, (t - 0.515) / 0.062)
        ring = []
        for i in range(20):
            a = i * tau / 20
            p = arm_point(s, t) + u * (sin(a) * r) - y * (cos(a) * d)
            if t < 0.16:
                # Fan out the lower socket so the underside of the sleeve clears
                # the side seam when the shoulder adducts from the A-pose.
                p.x += s * 0.026 * max(0, -sin(a)) ** 2 * min(1, (0.16 - t) / 0.05)
            if t < 0.1:
                p.x += s * 0.009 * max(0, -sin(a)) ** 2 * (1 - t / 0.1)
                p.z -= 0.012 * max(0, sin(a)) * (1 - t / 0.1)
            ring.append(m.v(p, w))
        m.bridge(edge, ring, mat)
        edge = ring
    # Radial opening for the thumb; four separate finger tubes share interdigital webs.
    palm = [edge]
    for t, r, d in [
        (0.563, 0.024, 0.034),
        (0.584, 0.025, 0.040),
        (0.609, 0.023, 0.044),
        (0.631, 0.019, 0.041),
    ]:
        ring = [
            m.v(arm_point(s, t) + u * (r * sin(i * tau / 20)) - y * (d * cos(i * tau / 20)), hand)
            for i in range(20)
        ]
        m.bridge(palm[-1], ring, "Skin", [18, 19, 0, 1] if len(palm) in (2, 3) else ())
        palm.append(ring)
    thumb = (
        [palm[1][i] for i in (-2, -1, 0, 1, 2)]
        + [palm[2][2]]
        + [palm[3][i] for i in (2, 1, 0, -1, -2)]
        + [palm[2][-2]]
    )
    for t, off, dep, r in [
        (0.590, -0.004, -0.051, 0.013),
        (0.607, -0.012, -0.064, 0.012),
        (0.630, -0.019, -0.066, 0.011),
        (0.639, -0.022, -0.065, 0.007),
    ]:
        axis = Vector((0.707107 * s, 0, -0.707107))
        cross = -y * (0.40 if t < 0.6 else 0.94) - axis * (1.09 if t < 0.6 else 0.32)
        ring = [
            m.v(
                arm_point(s, t)
                + u * (off + r * sin(tau * i / 12 - pi / 3))
                + y * dep
                + cross * (r * cos(tau * i / 12 - pi / 3)),
                hand,
            )
            for i in range(12)
        ]
        m.bridge(thumb, ring, "Skin")
        thumb = ring
    m.cap(thumb, "Skin", hand)
    # Map knuckle cross section to a rounded rectangle, with 4 equal channels.
    base = palm[-1]
    webs = []
    for i in range(5):
        pos = arm_point(s, 0.631) + y * ((i - 2) * 0.020)
        m.verts[base[2 * i + 1]] = pos + u * 0.014
        m.verts[base[19 - 2 * i]] = pos - u * 0.014
        webs.append(base[0] if i == 0 else base[10] if i == 4 else m.v(pos, hand))
    for j, length in enumerate((0.076, 0.082, 0.075, 0.061)):
        k = 1 + 2 * j
        loop = [
            webs[j],
            base[k],
            base[k + 1],
            base[k + 2],
            webs[j + 1],
            base[18 - k],
            base[19 - k],
            base[20 - k],
        ]
        for f, r in [(0.12, 0.010), (0.42, 0.0096), (0.63, 0.009), (0.90, 0.008), (0.98, 0.005)]:
            p = arm_point(s, 0.631 + length * f) + y * ((j - 1.5) * 0.0205) - u * (0.027 * f * f)
            ring = [m.v(p + u * (sin(i * pi / 4) * r) - y * (cos(i * pi / 4) * r), hand) for i in range(8)]
            m.bridge(loop, ring, "Skin")
            loop = ring
        m.cap(loop, "Skin", hand)


def leg(m, edge, s, n):
    thigh, shin, foot = n + "UpLeg", n + "Leg", n + "Foot"
    for z, x, y, r, d in [
        (0.783, 0.095, 0.006, 0.090, 0.109),
        (0.746, 0.096, 0, 0.089, 0.106),
        (0.682, 0.097, -0.004, 0.087, 0.099),
        (0.603, 0.099, -0.009, 0.083, 0.093),
        (0.567, 0.099, -0.011, 0.081, 0.090),
        (0.542, 0.099, -0.013, 0.083, 0.087),
        (0.525, 0.099, -0.014, 0.080, 0.084),
        (0.508, 0.099, -0.016, 0.081, 0.086),
        (0.488, 0.100, -0.013, 0.079, 0.084),
        (0.467, 0.101, -0.010, 0.077, 0.082),
        (0.438, 0.101, -0.004, 0.079, 0.086),
        (0.383, 0.102, 0.007, 0.079, 0.087),
        (0.303, 0.103, 0.013, 0.074, 0.080),
        (0.220, 0.104, 0.013, 0.069, 0.076),
        (0.181, 0.104, 0.012, 0.069, 0.074),
        (0.159, 0.104, 0.010, 0.071, 0.074),
        (0.146, 0.104, 0.010, 0.069, 0.071),
        (0.136, 0.104, 0.010, 0.064, 0.067),
        (0.132, 0.104, 0.010, 0.064, 0.066),
        (0.127, 0.104, 0.010, 0.063, 0.066),
        (0.125, 0.104, 0.010, 0.063, 0.066),
        (0.125, 0.104, 0.010, 0.049, 0.051),
    ]:
        if z > 0.66:
            w = blend("Hips", thigh, (0.944 - z) / 0.234)
        elif z > 0.243:
            w = blend(thigh, shin, (0.657 - z) / 0.296)
        else:
            w = blend(shin, foot, (0.232 - z) / 0.108)
        ring = []
        for i in range(20):
            a = tau * (i - 3) / 20
            if i in (7, 9):
                a = pi / 2 + (i - 8) * 0.19
            dr = (0.003 * sin(5 * a + 34 * z) + 0.0018 * cos(3 * a - 15 * z)) * (1 if z > 0.14 else 0.12)
            dz = (0.009 * sin(a * 2 + z * 36) + 0.003 * cos(a * 3)) * (
                exp(-(((z - 0.51) / 0.065) ** 2)) + exp(-(((z - 0.17) / 0.032) ** 2))
            )
            if z == 0.783:
                dz = 0.023 * min(0, sin(a))
            if z > 0.70:
                dr -= 0.009 * max(0, cos(a)) ** 3
            # Fade the medial thigh into the shared saddle rather than dragging
            # the inseam forward with the outside of a raised knee.
            local = w
            inner = max(0, -sin(a)) ** 3
            if z > 0.65:
                local = blend("Hips", thigh, (0.944 - z - 0.016 * inner) / 0.234)
            ring.append(m.v((s * (x + sin(a) * (r + dr)), y - cos(a) * (d + dr), z + dz), local))
        m.bridge(edge, ring, "Cuff" if z < 0.136 else lambda i: "Tape" if i in (7, 8) else "Track")
        edge = ring
    sneaker(m, edge, s, n)


def sneaker(m, edge, s, n):
    foot = n + "Foot"
    # Profile runs from the tongue and padded collar to the toe box, welt and dark tread.
    for z, rx, front, back, mat in [
        (0.119, 0.052, 0.056, 0.062, "Trainer"),
        (0.115, 0.058, 0.065, 0.069, "Trainer"),
        (0.110, 0.061, 0.078, 0.072, "Trainer"),
        (0.100, 0.062, 0.103, 0.075, "Suede"),
        (0.082, 0.063, 0.139, 0.077, "Trainer"),
        (0.070, 0.063, 0.178, 0.077, "Trainer"),
        (0.056, 0.064, 0.195, 0.077, "Trainer"),
        (0.041, 0.064, 0.201, 0.077, "Suede"),
        (0.036, 0.067, 0.204, 0.079, "Foam"),
        (0.031, 0.068, 0.205, 0.079, "Trainer"),
        (0.014, 0.068, 0.205, 0.079, "Trainer"),
        (0.011, 0.067, 0.204, 0.078, "Foam"),
        (0.003, 0.067, 0.203, 0.077, "Outsole"),
        (0, 0.063, 0.200, 0.074, "Outsole"),
    ]:
        ring = []
        for i in range(20):
            a = tau * (i - 3) / 20
            c = cos(a)
            h = sin(a)
            py = (back - front) * 0.5 - (back + front) * 0.5 * copysign(abs(c) ** 0.82, c)
            px = 0.104 + rx * copysign(abs(h) ** 0.77, h) * (1 + 0.075 * c) - 0.005 * max(0, c) ** 2
            pz = (
                z
                + max(0, c) ** 6 * (0.012 if z < 0.05 else 0.002)
                - 0.009 * max(0, c) ** 2 * exp(-(((z - 0.082) / 0.022) ** 2))
            )
            ring.append(m.v((s * px, py, pz), blend(foot, n + "ToeBase", (-py - 0.093) / 0.077)))
        m.bridge(edge, ring, mat)
        edge = ring
    m.cap(edge, "Outsole", foot)
    # Cross-lacing follows the sloped vamp. The lace ends bury into the eyestays.
    for j in range(4):
        p = Vector((s * 0.104, -0.073 - j * 0.019, 0.114 - j * 0.0118))
        prev = None
        for f in (-1, -0.76, 0, 0.76, 1):
            mid = p + Vector((f * 0.041, 0.003 * f * (-1) ** j, -0.013 * f * f))
            row = [
                m.v(mid + Vector((0, 0.004 * cos(a), 0.003 * sin(a))), foot)
                for a in [i * tau / 6 for i in range(6)]
            ]
            if prev:
                m.bridge(prev, row, "Lace")
            else:
                m.cap(row, "Lace", foot)
            prev = row
        m.cap(prev, "Lace", foot)
