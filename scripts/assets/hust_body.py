"""A-pose cage in metres. Each branch extrudes the boundary of an opening in its parent.
Rebuilt torso, trapezius/deltoid shoulder slope, rounded armhole/sleeve drape, arms, and
neck proportions to match the HUST student turnaround reference sheet while keeping the
same Mixamo-compatible skeleton names and closed manifold quad topology.
"""

from math import atan2, copysign, cos, exp, pi, sin, tau

from hust_uniform import swatch
from mathutils import Vector

SIDES = [(1, "Left"), (-1, "Right")]
ROOT = Vector((0, 0, 0.918))

# Shoulder socket positioned naturally at the rounded deltoid center (~40-45 deg A-pose).
# Keeping exact 45 deg ray matches retarget()'s quaternion offset cleanly.
_SH_ORIGIN_X = 0.184
_SH_ORIGIN_Y = 0.008
_SH_ORIGIN_Z = 1.358


def skeleton():
    yield "Hips", None, ROOT, (0, 0, 1.032)
    yield "Spine", "Hips", (0, 0, 1.032), (0, 0, 1.148)
    yield "Spine1", "Spine", (0, 0, 1.148), (0, 0, 1.268)
    yield "Spine2", "Spine1", (0, 0, 1.268), (0, 0.005, 1.418)
    yield "Neck", "Spine2", (0, 0.005, 1.418), (0, -0.003, 1.494)
    yield "Head", "Neck", (0, -0.003, 1.494), (0, -0.002, 1.718)
    for s, n in SIDES:
        sh, el, wr, tip = [arm_point(s, t) for t in (0, 0.289, 0.545, 0.712)]
        yield n + "Shoulder", "Spine2", (0.032 * s, 0.006, 1.392), sh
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
    return Vector(
        (
            s * (_SH_ORIGIN_X + t * 0.707107),
            _SH_ORIGIN_Y - 0.13 * max(0, t - 0.289),
            _SH_ORIGIN_Z - t * 0.707107,
        )
    )


def blend(a, b, x):
    t = max(0.0, min(1.0, x))
    t = t * t * (3.0 - 2.0 * t)
    return {a: 1.0 - t, b: t}


def _smooth(t):
    t = max(0.0, min(1.0, t))
    return t * t * (3.0 - 2.0 * t)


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


def _torso_center_y(z):
    # Subtle natural human S-curve: slight pelvic tuck, gentle lumbar forward curve,
    # slight thoracic round back, cervical forward tilt up to head.
    return (
        0.008 * exp(-(((z - 0.88) / 0.10) ** 2))
        - 0.006 * exp(-(((z - 1.06) / 0.10) ** 2))
        + 0.009 * exp(-(((z - 1.29) / 0.12) ** 2))
        - 0.008 * _smooth((z - 1.38) / 0.12)
    )


def trunk(m):
    # Smooth athletic t-shirt silhouette with soft tucked hem, gentle waist taper,
    # anatomical ribcage/pectoral depth, natural sloping trapezius (no boxy coat-hanger),
    # snug curved crew-neck collar, and proportional neck flowing into the jawline.
    rows = [
        # Tucked pants waist inside shirt hem
        (0.844, 0.176, 0.114, "Track"),
        (0.883, 0.175, 0.112, "Track"),
        (0.916, 0.171, 0.108, "Track"),
        (0.930, 0.167, 0.104, "Track"),
        # Shirt hem return + clean slim bottom band (no bell-bottom flare)
        (0.932, 0.173, 0.112, "Rib"),
        (0.922, 0.178, 0.116, "Rib"),
        (0.924, 0.180, 0.117, "Rib"),
        (0.936, 0.179, 0.116, "Rib"),
        (0.939, 0.178, 0.115, "Thread"),
        # Lower shirt gently skimming hip -> waist -> ribs
        (0.955, 0.176, 0.114, "Jersey"),
        (0.985, 0.172, 0.112, "Jersey"),
        (1.018, 0.168, 0.109, "Jersey"),
        (1.055, 0.164, 0.107, "Jersey"),
        (1.092, 0.163, 0.107, "Jersey"),
        (1.132, 0.166, 0.110, "Jersey"),
        (1.175, 0.171, 0.114, "Jersey"),
        (1.216, 0.177, 0.118, "Jersey"),
        # Armhole band (k=17..23): chest/lats gently widening toward deltoid base
        (1.250, 0.182, 0.121, "Jersey"),
        (1.278, 0.186, 0.123, "Jersey"),
        (1.305, 0.188, 0.124, "Jersey"),
        (1.334, 0.188, 0.122, "Jersey"),
        (1.362, 0.184, 0.116, "Jersey"),
        (1.388, 0.174, 0.106, "Jersey"),
        (1.408, 0.156, 0.095, "Jersey"),
        # Natural sloping trapezius (no flat horizontal shelf!)
        (1.425, 0.128, 0.084, "Jersey"),
        (1.440, 0.098, 0.075, "Jersey"),
        # Crew-neck ribbed collar — lies FLAT and snug along trapezius & clavicle (no turtleneck lip!)
        (1.445, 0.079, 0.067, "Thread"),
        (1.449, 0.073, 0.063, "Rib"),
        (1.452, 0.066, 0.058, "Rib"),
        (1.451, 0.058, 0.053, "Rib"),
        (1.449, 0.052, 0.049, "Rib"),
        # Neck — slimmer, shorter-medium, tilted gently forward into smooth submental curve
        (1.460, 0.048, 0.047, "Skin"),
        (1.480, 0.046, 0.046, "Skin"),
        (1.498, 0.045, 0.045, "Skin"),
    ]
    rings = []
    for k, (z, rx, ry, mat) in enumerate(rows):
        ring = []
        cy = _torso_center_y(z)
        for i in range(32):
            a = tau * i / 32
            x = sin(a)
            y = -cos(a)  # -1 front, +1 back

            # Bone weights — smooth natural transitions
            if k < 2:
                w = blend(
                    "Hips",
                    ("Left" if x > 0 else "Right") + "UpLeg",
                    (0.42 if k == 0 else 0.16) * min(1.0, abs(x) * 2.5),
                )
            elif z < 1.075:
                w = blend("Hips", "Spine", (z - 0.925) / 0.150)
            elif z < 1.190:
                w = blend("Spine", "Spine1", (z - 1.075) / 0.115)
            elif z < 1.320:
                w = blend("Spine1", "Spine2", (z - 1.190) / 0.130)
            elif k <= 25:
                w = blend("Spine2", ("Left" if x > 0 else "Right") + "Shoulder", max(0.0, abs(x) - 0.35) * 1.1)
            elif k <= 30:
                w = {"Spine2": 0.60, "Neck": 0.40}
            elif k == 31:
                w = {"Spine2": 0.32, "Neck": 0.68}
            elif k == 32:
                w = {"Spine2": 0.12, "Neck": 0.80, "Head": 0.08}
            else:
                w = {"Neck": 0.72, "Head": 0.28}

            # Subtle anatomical cross-section shaping (chest, sternum, scapula, spine furrow)
            chest_band = exp(-(((z - 1.29) / 0.085) ** 2))
            front_w = max(0.0, -y)
            back_w = max(0.0, y)
            # Soft rounded pectoral fullness + tiny central sternum dip
            pec = chest_band * front_w * (0.008 * exp(-(((abs(x) - 0.45) / 0.28) ** 2)) - 0.003 * exp(-((x / 0.18) ** 2)))
            # Gentle upper back scapula fullness + shallow spine furrow
            scap = chest_band * back_w * (0.005 * exp(-(((abs(x) - 0.42) / 0.28) ** 2)) - 0.0035 * exp(-((x / 0.16) ** 2)))
            # Subtle soft drape below ribcage (much cleaner than old lumpy clay rings)
            fold = exp(-(((z - 1.00) / 0.09) ** 2)) * (0.0022 * sin(5 * a + z * 14) + 0.0014 * cos(7 * a - z * 22))
            # Soft superellipse squaring across torso (never round sausage cylinder!)
            sq = 1.0 + (0.055 if k < 25 else 0.0) * (x * x * y * y * 4.0)

            px = (rx * sq + fold) * x
            py = cy + (ry * sq + fold) * y - pec + scap
            pz = z

            # Slight upward arch in center front hem / pants seat clearance
            if k == 0:
                pz -= 0.021 * y * y
            if k < 3:
                py += 0.007 * front_w * front_w
            # Gentle fabric ripple near hem
            if 9 <= k <= 14:
                pz += 0.0025 * sin(3 * a + z * 12) * exp(-(((z - 0.99) / 0.07) ** 2))

            # Crew-neck collar dips gracefully at the front collarbone notch and lies flat
            if 24 <= k <= 30:
                dip_t = _smooth((k - 24) / 4.0) * (1.0 if k <= 30 else 0.0)
                collar_dip = 0.030 * (front_w ** 1.65) * dip_t
                collar_lift = 0.003 * (x * x) * dip_t
                pz = pz - collar_dip + collar_lift
            elif k == 31:
                pz -= 0.017 * (front_w ** 1.55)
            elif k == 32:
                pz -= 0.008 * (front_w ** 1.45)

            # Subtle forward tilt of neck & soft Adam's apple / SCM warmth
            if k >= 31:
                py -= 0.002 * front_w * exp(-((x / 0.25) ** 2))

            ring.append(m.v((px, py, pz), w))
        rings.append(ring)

    # Smoothly shape the armhole perimeter rings on BOTH sides into clean rounded ovals
    # centered directly around the shoulder socket so the sleeve branches with ZERO spikes.
    armhole_k_range = (19, 23)  # Faces skipped for k in (20, 21, 22, 23) and i in 5..10 / 21..26
    for s, n in SIDES:
        perimeter_idx = (
            [(21, 5), (22, 5)]
            + [(23, i) for i in range(5, 12)]
            + [(22, 11), (21, 11), (20, 11)]
            + [(19, i) for i in range(11, 4, -1)]
            + [(20, 5)]
        )
        # Compute clean rounded-oval armhole targets in the local YZ plane tilted along shoulder slope
        cx = s * 0.178
        cz = 1.342
        ry_hole = 0.070
        rz_hole = 0.076
        for idx, (rk, ri) in enumerate(perimeter_idx):
            vid = rings[rk][s * ri % 32]
            p = m.verts[vid]
            # Parameter angle matching sleeve: 0=front(-Y), pi/2=top(+Z), pi=back(+Y), 3pi/2=bottom(-Z)
            ang = idx * tau / len(perimeter_idx)
            ty = -cos(ang) * ry_hole
            tz = sin(ang) * rz_hole
            # Subtle torso-wrapping curve in X so top curves nicely onto trapezius/deltoid
            # and front/back tuck gently onto pec/scapula plane.
            tx = cx + s * (0.012 * cos(ang) * cos(ang) - 0.016 * max(0.0, sin(ang)) ** 1.6 - 0.008 * max(0.0, -sin(ang)) ** 1.4)
            target = Vector((tx, _torso_center_y(cz + tz) + ty, cz + tz))
            # Strong blend (0.78) removes rectangular corners cleanly while staying anchored to torso
            m.verts[vid] = p.lerp(target, 0.78)

    # Create torso faces (skipping the two clean oval armholes)
    for k in range(1, len(rows)):
        mat = rows[k][3]
        for i in range(32):
            if armhole_k_range[0] + 1 <= k <= armhole_k_range[1] and (5 <= i < 11 or 21 <= i < 27):
                continue
            j = (i + 1) % 32
            face = [rings[k - 1][i], rings[k - 1][j], rings[k][j], rings[k][i]]
            material = mat
            uv = None
            if mat == "Jersey" and 16 <= k <= 24:
                back = 8 <= i < 24
                uv = [
                    (
                        1024 + (-1 if back else 1) * 4400 * m.verts[p].x,
                        min(
                            800 if back else 1580,
                            max(
                                50 if back else 850,
                                (445 if back else 1235) + (1.315 - m.verts[p].z) * 4400,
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

    # Front and back share a short gusset turning down the two thighs.
    gusset = [m.v((0, y, z), "Hips") for y, z in [(0.068, 0.796), (0.005, 0.782), (-0.052, 0.796)]]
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
    arm_b, fore, hand = n + "Arm", n + "ForeArm", n + "Hand"
    u = Vector((0.707107 * s, 0, 0.707107))
    y = Vector((0, 1, 0))
    # Snapshot exact opening vertices so the first sleeve rings blend smoothly from the
    # rounded torso armhole into a natural rounded deltoid cap -> crisp sleeve cuff ->
    # natural athletic arm (full bicep tapering to elbow, smooth forearm, slim wrist).
    hole_pts = [m.verts[v].copy() for v in edge]

    sleeve_spec = [
        # Soft rounded deltoid shoulder cap & trim athletic sleeve drape (clears ribcage cleanly)
        (0.018, 0.069, 0.072, "Jersey", 0.55),
        (0.048, 0.070, 0.072, "Jersey", 0.85),
        (0.088, 0.066, 0.068, "Jersey", 1.0),
        (0.132, 0.063, 0.064, "Jersey", 1.0),
        (0.160, 0.061, 0.062, "Jersey", 1.0),
        # Slim turned cuff trim
        (0.164, 0.062, 0.063, "Thread", 1.0),
        (0.177, 0.061, 0.062, "Rib", 1.0),
        (0.181, 0.060, 0.061, "Rib", 1.0),
        (0.178, 0.050, 0.049, "Rib", 1.0),
        # Natural bare arm: bicep fuller than forearm, smooth taper to wrist
        (0.188, 0.049, 0.048, "Skin", 1.0),
        (0.220, 0.047, 0.046, "Skin", 1.0),
        (0.256, 0.044, 0.043, "Skin", 1.0),
        (0.278, 0.041, 0.040, "Skin", 1.0),
        (0.292, 0.041, 0.039, "Skin", 1.0),
        (0.312, 0.042, 0.041, "Skin", 1.0),
        (0.348, 0.044, 0.042, "Skin", 1.0),
        (0.390, 0.041, 0.039, "Skin", 1.0),
        (0.455, 0.034, 0.033, "Skin", 1.0),
        (0.510, 0.026, 0.029, "Skin", 1.0),
        (0.545, 0.023, 0.027, "Skin", 1.0),
    ]
    for t, r, d, mat, tube_blend in sleeve_spec:
        if t < 0.13:
            w = blend(n + "Shoulder", arm_b, (t + 0.02) / 0.18)
        elif t < 0.45:
            w = blend(arm_b, fore, (t - 0.195) / 0.195)
        else:
            w = blend(fore, hand, (t - 0.512) / 0.062)
        ring = []
        for i in range(20):
            a = i * tau / 20
            # Pure circular/elliptical target along arm ray
            tube_p = arm_point(s, t) + u * (sin(a) * r) - y * (cos(a) * d)
            if t < 0.15:
                # Subtle natural rounded deltoid fullness on top (+u) and gentle drop underneath (-u)
                # (NO violent sideways spike!)
                deltoid_env = exp(-(((t - 0.055) / 0.048) ** 2))
                tube_p += u * (0.006 * max(0.0, sin(a)) * deltoid_env)
                tube_p -= u * (0.004 * max(0.0, -sin(a)) * (1.0 - t / 0.15))
            if tube_blend < 1.0:
                # Extrude slightly along arm axis from the exact hole vertex and smoothly morph to tube
                extrude_d = t * 0.65
                ext_p = hole_pts[i] + Vector((s * 0.707107 * extrude_d, 0, -0.707107 * extrude_d))
                p = ext_p.lerp(tube_p, tube_blend)
            else:
                p = tube_p
            ring.append(m.v(p, w))
        m.bridge(edge, ring, mat)
        edge = ring

    # Radial opening for the thumb; four separate finger tubes share interdigital webs.
    palm = [edge]
    for t, r, d in [
        (0.563, 0.023, 0.033),
        (0.584, 0.024, 0.039),
        (0.609, 0.022, 0.043),
        (0.631, 0.018, 0.040),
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
        (0.590, -0.004, -0.050, 0.0125),
        (0.607, -0.012, -0.062, 0.0115),
        (0.630, -0.019, -0.064, 0.0105),
        (0.639, -0.022, -0.063, 0.0068),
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
    base = palm[-1]
    webs = []
    for i in range(5):
        pos = arm_point(s, 0.631) + y * ((i - 2) * 0.0195)
        m.verts[base[2 * i + 1]] = pos + u * 0.0135
        m.verts[base[19 - 2 * i]] = pos - u * 0.0135
        webs.append(base[0] if i == 0 else base[10] if i == 4 else m.v(pos, hand))
    for j, length in enumerate((0.075, 0.081, 0.074, 0.060)):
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
        for f, r in [(0.12, 0.0098), (0.42, 0.0093), (0.63, 0.0086), (0.90, 0.0076), (0.98, 0.0048)]:
            p = arm_point(s, 0.631 + length * f) + y * ((j - 1.5) * 0.020) - u * (0.027 * f * f)
            ring = [m.v(p + u * (sin(i * pi / 4) * r) - y * (cos(i * pi / 4) * r), hand) for i in range(8)]
            m.bridge(loop, ring, "Skin")
            loop = ring
        m.cap(loop, "Skin", hand)


def leg(m, edge, s, n):
    thigh, shin, foot = n + "UpLeg", n + "Leg", n + "Foot"
    for z, x, y, r, d in [
        (0.783, 0.095, 0.006, 0.089, 0.107),
        (0.746, 0.096, 0, 0.088, 0.104),
        (0.682, 0.097, -0.004, 0.086, 0.097),
        (0.603, 0.099, -0.009, 0.082, 0.091),
        (0.567, 0.099, -0.011, 0.080, 0.088),
        (0.542, 0.099, -0.013, 0.081, 0.085),
        (0.525, 0.099, -0.014, 0.079, 0.083),
        (0.508, 0.099, -0.016, 0.080, 0.084),
        (0.488, 0.100, -0.013, 0.078, 0.082),
        (0.467, 0.101, -0.010, 0.076, 0.080),
        (0.438, 0.101, -0.004, 0.077, 0.084),
        (0.383, 0.102, 0.007, 0.076, 0.084),
        (0.303, 0.103, 0.013, 0.071, 0.077),
        (0.220, 0.104, 0.013, 0.066, 0.072),
        (0.181, 0.104, 0.012, 0.066, 0.070),
        (0.159, 0.104, 0.010, 0.068, 0.071),
        (0.146, 0.104, 0.010, 0.065, 0.068),
        (0.136, 0.104, 0.010, 0.059, 0.062),
        (0.132, 0.104, 0.010, 0.058, 0.061),
        (0.127, 0.104, 0.010, 0.057, 0.060),
        (0.125, 0.104, 0.010, 0.057, 0.060),
        (0.125, 0.104, 0.010, 0.047, 0.049),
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
            dr = (0.0024 * sin(5 * a + 34 * z) + 0.0014 * cos(3 * a - 15 * z)) * (1 if z > 0.14 else 0.10)
            dz = (0.007 * sin(a * 2 + z * 36) + 0.0024 * cos(a * 3)) * (
                exp(-(((z - 0.51) / 0.065) ** 2)) + exp(-(((z - 0.17) / 0.032) ** 2))
            )
            if z == 0.783:
                dz = 0.023 * min(0, sin(a))
            if z > 0.70:
                dr -= 0.009 * max(0, cos(a)) ** 3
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
    for z, rx, front, back, mat in [
        (0.119, 0.050, 0.055, 0.061, "Trainer"),
        (0.115, 0.056, 0.064, 0.068, "Trainer"),
        (0.110, 0.059, 0.077, 0.071, "Trainer"),
        (0.100, 0.060, 0.102, 0.074, "Suede"),
        (0.082, 0.061, 0.138, 0.076, "Trainer"),
        (0.070, 0.061, 0.176, 0.076, "Trainer"),
        (0.056, 0.062, 0.193, 0.076, "Trainer"),
        (0.041, 0.062, 0.199, 0.076, "Suede"),
        (0.036, 0.065, 0.202, 0.078, "Foam"),
        (0.031, 0.066, 0.203, 0.078, "Trainer"),
        (0.014, 0.066, 0.203, 0.078, "Trainer"),
        (0.011, 0.065, 0.202, 0.077, "Foam"),
        (0.003, 0.065, 0.201, 0.076, "Outsole"),
        (0, 0.061, 0.198, 0.073, "Outsole"),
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
    for j in range(4):
        p = Vector((s * 0.104, -0.073 - j * 0.019, 0.114 - j * 0.0118))
        prev = None
        for f in (-1, -0.76, 0, 0.76, 1):
            mid = p + Vector((f * 0.040, 0.003 * f * (-1) ** j, -0.013 * f * f))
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
