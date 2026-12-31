"""Stylized youthful Vietnamese university student portrait.
All control points are in mm; -Y faces the viewer.
Rebuilt from scratch to fix the cursed long neck shelf, hollow sunken cheeks, narrow head,
uncanny winged-eyeliner eyes, flat slit mouth, and sharp faceted helmet hair.
"""

import itertools
from math import cos, exp, pi, radians, sin, sqrt

from mathutils import Vector


def _v(m, p, bone="Head"):
    return m.v(tuple(c * 0.001 for c in p), bone)


def _join(m, a, b, mat):
    for i in range(len(a)):
        m.f([a[i - 1], a[i], b[i], b[i - 1]], mat)


def _fan(m, ring, point, mat):
    tip = _v(m, point)
    for i in range(len(ring)):
        m.f([ring[i - 1], ring[i], tip], mat)


def _sample(table, t):
    for a, b in itertools.pairwise(table):
        if t <= b[0]:
            u = max(0.0, (t - a[0]) / (b[0] - a[0]))
            return tuple(x + (y - x) * u for x, y in zip(a[1:], b[1:]))
    return table[-1][1:]


# Proportional youthful male head (~7.3 heads tall with hair crown at ~1758mm):
# Height (mm), cheek half-width, front facial plane (-Y), occiput (+Y), nose proj, nose width.
# Smooth submental curve starting right above neck top (1500mm) so chin NEVER juts like a shelf.
_PROFILE = (
    (1503, 47, 48, 52, 0, 12),   # seamless throat entry matching neck ring (rx=46, ry=46)
    (1509, 50, 58, 56, 0, 12),   # gentle curved submental underside (NO sharp step!)
    (1515, 53, 68, 61, 0, 12),   # smooth jaw transition under chin
    (1522, 57, 77, 67, 0, 12),   # soft chin bottom
    (1530, 61, 83, 73, 0, 12),   # chin pad (slightly tapered youthful V-shape)
    (1539, 66, 86, 78, 0, 12),   # lower jaw angle
    (1548, 70, 88, 83, 0, 12),   # lower lip level
    (1556, 74, 88, 87, 0, 12),   # mouth corners / soft friendly cheeks
    (1565, 76, 89, 91, 0, 12),   # upper lip / philtrum base
    (1574, 78, 89, 95, 2, 11),   # subnasale (base of nose)
    (1582, 80, 89, 98, 13, 12),  # nostrils / alae wings
    (1590, 81, 89, 100, 21.5, 10), # nose tip (crisp friendly rounded projection)
    (1599, 82, 89, 102, 16.5, 9),  # lower nasal bridge
    (1609, 82, 89, 104, 11, 9),  # mid bridge
    (1619, 82, 89, 105, 6.5, 10),  # eye line / nasion soft hollow
    (1629, 81, 90, 106, 4, 12),  # upper eyelid / orbital ridge
    (1640, 82, 92, 106, 2, 15),  # brow ridge gentle fullness
    (1653, 82, 92, 105, 0, 15),  # lower forehead
    (1669, 81, 90, 102, 0, 15),  # mid forehead
    (1688, 77, 83, 96, 0, 15),   # upper forehead
    (1707, 68, 71, 84, 0, 15),   # frontal boss / hairline
    (1723, 54, 55, 67, 0, 15),   # upper crown
    (1735, 34, 34, 44, 0, 15),   # crown cap
    (1741, 14, 15, 20, 0, 15),   # vertex ring
)
_ANGLES = (
    0,
    3,
    6,
    9,
    13,
    18,
    24,
    30,
    36,
    43,
    50,
    58,
    67,
    78,
    90,
    99,
    108,
    117,
    126,
    135,
    144,
    153,
    162,
    171,
    180,
)


def _contour(z, w, front, back, nose, bridge):
    points = []
    for deg in _ANGLES:
        a = radians(deg)
        x, c = w * sin(a), cos(a)
        # Smooth upward sweep along the jawline towards the ear (gentle crisp angle, no hard shelf)
        jaw_t = max(0.0, (1605 - z) / 102.0)
        lift = (jaw_t ** 1.55) * (14.0 * (1.0 - max(0.0, c) ** 2.2) + 9.0 * max(0.0, -c))
        mid = (back - front) * 0.5
        if c < 0:
            y = mid - c * (back - mid)
        else:
            # Slightly defined youthful jawline wrap (avoids egg/balloon chin while staying warm)
            power = 1.54 - 0.28 * exp(-(((z - 1518) / 26.0) ** 2))
            y = -front + (mid + front) * (1.0 - c) ** power

            def mound(cx, cz, rx, rz, ax=x):
                return exp(-(((ax - cx) / rx) ** 2) - ((z - cz) / rz) ** 2)

            # NOTE: In -Y-facing coords, NEGATIVE y is FORWARD toward viewer,
            # POSITIVE y is BACKWARD into head!
            y += c * (
                # Gentle rounded eye-socket recess (only subtle 3.2mm so eyes sit naturally)
                +3.2 * mound(32, 1619, 19, 10)
                # Soft healthy youthful cheeks (PUSH FORWARD -y, zero gaunt hollowing!)
                - 4.6 * mound(34, 1592, 26, 22)
                # Subtle brow ridge rounding forward
                - 2.8 * mound(30, 1640, 24, 9)
                # Soft chin pad warmth
                - 2.4 * mound(0, 1528, 17, 11)
                # Soft upper & lower lip pillow volume sculpted directly in the face mesh
                - 3.4 * mound(0, 1561, 16, 5.5)
                - 3.2 * mound(0, 1549, 14, 5.2)
                # Tiny soft crease between lower lip and chin (mentolabial groove)
                + 2.2 * mound(0, 1538, 13, 4.5)
                # Clean nose bridge + soft rounded tip + subtle nostril wings
                - nose * exp(-((x / bridge) ** 2))
                - 3.8 * exp(-(((abs(x) - 11.5) / 5.5) ** 2) - ((z - 1582) / 5.5) ** 2)
                # Gentle soft dimple-free cheek rounding towards temples
                + 1.6 * mound(52, 1630, 16, 16)
            )
        points.append((x, y, z + lift))
    return points


def _skin(m, neck):
    rows = [_contour(*row) for row in _PROFILE]
    root = []
    # Smooth neck-to-submental transition ring right above top of trunk neck (1500mm)
    for i in range(32):
        a = 2 * pi * i / 32
        c = cos(a)
        front_w = max(0.0, -c)
        root.append(
            _v(
                m,
                (
                    46.5 * sin(a),
                    -4 - 46.5 * c,
                    1502.5 - 3.5 * front_w + 3.5 * max(0.0, c),
                ),
                {"Head": 0.55, "Neck": 0.45},
            )
        )
    _join(m, neck, root, "Skin")
    prev = None
    for ri, row in enumerate(rows):
        # Smoothly blend jaw/throat skin weights for clean head turn without pinching
        bone_w = {"Head": 0.85, "Neck": 0.15} if ri == 0 else ("Head" if ri > 1 else {"Head": 0.94, "Neck": 0.06})
        ring = [_v(m, p, bone_w) for p in row] + [_v(m, (-x, y, z), bone_w) for x, y, z in row[-2:0:-1]]
        if prev is None:
            angles = list(_ANGLES) + [360 - d for d in _ANGLES[-2:0:-1]] + [360]
            i = j = 0
            while i < 32 or j < 48:
                face = [root[i % 32], ring[j % 48]]
                if j < 48 and (i == 32 or angles[j + 1] <= (i + 1) * 11.25):
                    j += 1
                    face.append(ring[j % 48])
                else:
                    i += 1
                    face.append(root[i % 32])
                m.f(face, "Skin")
        else:
            _join(m, prev, ring, "Skin")
        prev = ring
    _fan(m, prev, (0, 2, 1742), "Skin")

    def surface(x, z):
        def at(row):
            return _sample(row[:15], abs(x))

        last_y, last_z = at(rows[0])
        for row in rows[1:]:
            y, height = at(row)
            if height >= z:
                return last_y + (y - last_y) * (z - last_z) / (height - last_z)
            last_y, last_z = y, height
        return last_y

    return surface


def _ribbon(m, spine, material):
    """Tapered soft rounded ribbon cross-section; spine entries: x, y, z, half width."""
    prev = None
    for x, y, z, w in spine[1:-1]:
        ring = [
            _v(m, (x, y - w * 0.28, z)),
            _v(m, (x, y + w * 0.2, z - w)),
            _v(m, (x, y + 1.8 * w + 1.0, z)),
            _v(m, (x, y + w * 0.2, z + w)),
        ]
        if prev is None:
            _fan(m, ring, spine[0][:3], material)
        else:
            _join(m, prev, ring, material)
        prev = ring
    _fan(m, prev, spine[-1][:3], material)


def _eye(m, side, surface):
    # Expressive, warm, friendly rounded-almond eyes matching the stylized reference sheet
    # (NO heavy winged eyeliner flick, NO staring white ring around small iris!).
    cx = 31.5
    cz = 1618.5
    half_w = 17.5

    def point(u, v):
        x = side * (cx + half_w * u)
        z = cz + 1.6 * u + v
        # Slight convex eyeball dome clearly proud of socket skin (zero grazing/occlusion)
        dome = 3.5 * max(0.0, 1.0 - 0.85 * u * u - (v / 9.4) ** 2)
        y = surface(x, z) - 0.85 - dome
        return x, y, z

    def lid(u, top):
        return (9.2 if top else -6.4) * (max(0.0, 1.0 - u * u) ** 0.72)

    # Larger warm chestnut iris & crisp dark pupil so eyes read friendly and alive
    prev = None
    for radius, mat in ((4.8, "Ink"), (8.9, "Iris"), (9.7, "Ink"), (18.5, "Ivory")):
        ring = []
        for i in range(28):
            a = 2 * pi * i / 28
            u = cos(a)
            v = lid(u, sin(a) > 0)
            dist = sqrt((half_w * u) ** 2 + v * v)
            k = min(radius / max(dist, 0.001), {4.8: 0.72, 8.9: 0.90, 9.7: 0.96, 18.5: 1.0}[radius])
            # Gentle upward gaze toward viewer
            ring.append(_v(m, point(k * u - 0.03 * (1 - k), k * v + 0.55 * (1 - k))))
        if prev is None:
            _fan(m, ring, point(0, 0.4), mat)
        else:
            _join(m, prev, ring, mat)
        prev = ring
    _fan(m, prev, (side * cx, -75, cz), "Ivory")

    # Soft natural upper lash line (NO flared winged eyeliner!), tapering gently at corners
    top_path = []
    for i in range(15):
        u = -1.0 + i / 7.0
        v = lid(u, True)
        x, y, z = point(u, v)
        taper = sin((i / 14.0) * pi) ** 0.65
        w = 0.25 + 1.35 * taper
        top_path.append((x, y - 0.45, z + 0.45, w))
    _ribbon(m, top_path, "Ink")

    # Very subtle soft upper eyelid fold crease (warm shadow tint)
    crease_path = []
    for i in range(11):
        u = -0.82 + i * 1.64 / 10.0
        v = lid(u, True) + 3.8
        x, y, z = point(u, v)
        taper = sin((i / 10.0) * pi) ** 0.8
        crease_path.append((x, y + 0.2, z, 0.15 + 0.55 * taper))
    _ribbon(m, crease_path, "Ear")

    # Delicate warm lower lid shadow rim (soft, thin — NOT harsh dark band)
    low_path = []
    for i in range(11):
        u = -0.85 + i * 1.70 / 10.0
        v = lid(u, False)
        x, y, z = point(u, v)
        taper = sin((i / 10.0) * pi) ** 0.8
        low_path.append((x, y - 0.25, z - 0.25, 0.12 + 0.32 * taper))
    _ribbon(m, low_path, "Ear")

    # Crisp warm catchlight glints aligned with studio key light (upper left)
    for dx, dz, r in ((-2.8, 3.0, 1.9), (2.4, -2.5, 0.72)):
        gx, gy, gz = point(side * dx / half_w, dz)
        ring = [_v(m, (gx + r * cos(i * pi / 4), gy - 0.68, gz + r * sin(i * pi / 4))) for i in range(8)]
        _fan(m, ring, (gx, gy - 0.9, gz), "Glint")
        _fan(m, ring, (gx, gy + 0.9, gz), "Glint")

    # Friendly, natural, fuller dark eyebrows sitting balanced above the eyes
    brow = [
        (12, 1638.5, 0.0),
        (17, 1640.5, 3.1),
        (25, 1642.5, 3.65),
        (34, 1643.5, 3.55),
        (43, 1642.2, 2.95),
        (51, 1639.5, 1.95),
        (57, 1635.5, 0.0),
    ]
    path = []
    for x, z, w in brow:
        path.append((side * x, surface(x, z) - 1.15, z, w))
    _ribbon(m, path, "Ink")


def _features(m, surface):
    for s in (-1, 1):
        _eye(m, s, surface)
        # Soft nostril shadow hint beneath alae wings
        _ribbon(
            m,
            [
                (s * x, surface(x, z) - 0.45, z, w)
                for x, z, w in ((5.5, 1580.5, 0.0), (8.5, 1579.8, 0.95), (12.0, 1580.8, 0.85), (14.5, 1582.5, 0.0))
            ],
            "Ear",
        )
        # Natural ears positioned level from nose base (1580) to brow (1640), tucked gently
        prev = None
        for depth, scale, mat in (
            (-6, 0.62, "Skin"),
            (0, 0.96, "Skin"),
            (5, 0.94, "Skin"),
            (6, 0.78, "Skin"),
            (2.5, 0.58, "Ear"),
            (1.5, 0.30, "Ear"),
        ):
            ring = []
            for i in range(16):
                a = 2 * pi * i / 16
                v = scale * sin(a)
                u = scale * cos(a) * (1 + 0.18 * v)
                ring.append(
                    _v(
                        m,
                        (
                            s * (79 + u * 8.2 + v * 3.0 + depth * 0.75),
                            10 + u * 12.0 + v * 4.5 - depth * 0.55,
                            1609 + v * 26.5,
                        ),
                    )
                )
            if prev is None:
                _fan(m, ring, (s * 73, 14, 1609), mat)
            else:
                _join(m, prev, ring, mat)
            prev = ring
        _fan(m, prev, (s * 83, 6, 1608), "Ear")
        _lock(
            m,
            [(s * 80, 6, 1597), (s * 85, 14, 1609), (s * 83, 9, 1617), (s * 79, 0, 1616)],
            2.6,
            2.2,
            "Skin",
        )

    # Warm, natural, gentle symmetric smile on top of the sculpted lip volume
    # Soft rose lip tint + subtle dark espresso parting line (NO harsh flat slit!)
    for mat, offset, depth, width in (("Lips", -0.2, 0.9, 2.2), ("Ear", -0.05, 1.45, 0.58)):
        path = []
        for j in range(-10, 11):
            t = j / 10.0
            # Gentle happy curve turning softly up at mouth corners
            z = 1554.5 + 3.4 * (t * t) + 0.35 * cos(t * 2 * pi) + offset
            w = width * (1.0 - 0.62 * (t * t))
            path.append((t * 21.5, surface(t * 21.5, z) - depth, z, w))
        _ribbon(m, path, mat)


# Hairline framing forehead cleanly, covering temples, natural sideburns, and tapered nape.
_HAIRLINE = (
    (0, 1684),
    (20, 1684),
    (40, 1674),
    (50, 1664),
    (60, 1648),
    (70, 1610),  # sideburn dipping cleanly in front of ear
    (80, 1635),
    (90, 1638),
    (100, 1628),
    (110, 1594),
    (120, 1574),
    (150, 1560),
    (180, 1556),
)
# Plush rounded hair cap volume (matching reference sheet!)
_CAP = (
    (1552, 58, 78, 92),
    (1576, 72, 86, 102),
    (1608, 84, 91, 111),
    (1638, 88, 94, 114),
    (1666, 90, 96, 112),
    (1686, 90, 96, 109),
    (1706, 85, 91, 102),
    (1724, 75, 81, 91),
    (1738, 60, 64, 74),
    (1749, 43, 46, 54),
    (1756, 23, 27, 32),
    (1760, 0, 0, 0),
)


def _crop(m):
    prev = None
    for t in (0, 0.10, 0.21, 0.34, 0.48, 0.61, 0.72, 0.81, 0.89, 0.95, 0.988):
        ring = []
        for i in range(40):
            a = i * pi / 20
            (bottom,) = _sample(_HAIRLINE, min(i, 40 - i) * 9)
            z = bottom + (1760 - bottom) * t
            w, front, back = _sample(_CAP, z)
            c = cos(a)
            mid = (back - front) * 0.5
            y = mid - c * (back - mid) if c < 0 else -front + (mid + front) * (1.0 - c) ** 1.48
            x = sin(a) * w
            ring.append(_v(m, (x + 2.5 * t * t, y + 3.0 * t * t, z)))
        if prev is None:
            _fan(m, ring, (0, 8, 1646), "Hair")
        else:
            _join(m, prev, ring, "Hair")
        prev = ring
    _fan(m, prev, (2.5, 3, 1760), "Hair")


def _lock(m, points, width, depth, mat="Hair"):
    """Smooth rounded 10-vertex ribbon hair lock (ZERO sharp hexagonal facet triangles!)."""
    a, b, c, d = map(Vector, points)
    prev = None
    profile_xy = (
        (-1.00, 0.00),
        (-0.85, 0.46),
        (-0.48, 0.84),
        (0.00, 1.00),
        (0.48, 0.84),
        (0.85, 0.46),
        (1.00, 0.00),
        (0.62, -0.58),
        (0.00, -0.78),
        (-0.62, -0.58),
    )
    for t, size in ((0.08, 0.72), (0.24, 0.98), (0.42, 1.02), (0.60, 0.82), (0.76, 0.52), (0.89, 0.24), (0.96, 0.09)):
        u = 1.0 - t
        center = u**3 * a + 3 * u * u * t * b + 3 * u * t * t * c + t**3 * d
        tangent = (u * u * (b - a) + 2 * u * t * (c - b) + t * t * (d - c)).normalized()
        across = tangent.cross(center - Vector((0, 6, 1640))).normalized()
        out = across.cross(tangent)
        center -= out * (1.0 - t) * 2.2
        ring = [_v(m, center + size * (width * px * across + depth * py * out)) for px, py in profile_xy]
        if prev is None:
            _fan(m, ring, a, mat)
        else:
            _join(m, prev, ring, mat)
        prev = ring
    _fan(m, prev, d, mat)


def _hair(m):
    _crop(m)
    # Broader, softer layered bangs sweeping cleanly across forehead (NO uniform pointy sawtooth!)
    for control, w, h, mat in (
        # Right-side sweeping curtain bank (viewer's left)
        (((-24, -42, 1732), (-68, -74, 1734), (-88, -62, 1688), (-78, -32, 1642)), 25, 11, "Hair"),
        (((-18, -52, 1734), (-44, -92, 1740), (-78, -90, 1686), (-68, -56, 1652)), 24, 11, "Lock"),
        (((-20, -60, 1726), (-32, -96, 1728), (-60, -100, 1686), (-58, -76, 1656)), 20, 9, "Hair"),
        (((-16, -66, 1724), (-22, -98, 1724), (-42, -104, 1686), (-42, -82, 1654)), 17, 8, "Lock"),
        # Broad natural sweeping bangs curving across center -> viewer's right brow
        (((-18, -46, 1734), (20, -100, 1756), (78, -74, 1712), (86, -28, 1650)), 27, 13, "Hair"),
        (((-18, -56, 1734), (16, -98, 1748), (76, -102, 1696), (68, -74, 1646)), 26, 12, "Lock"),
        (((-18, -64, 1730), (10, -100, 1738), (58, -112, 1692), (54, -84, 1650)), 24, 10, "Hair"),
        (((-20, -64, 1726), (4, -110, 1730), (42, -115, 1690), (34, -92, 1648)), 22, 9, "Hair"),
        (((-18, -64, 1722), (-4, -106, 1718), (18, -114, 1686), (12, -94, 1656)), 20, 8, "Lock"),
        (((-12, -68, 1724), (22, -102, 1744), (56, -114, 1696), (46, -88, 1658)), 17, 8, "Lock"),
        (((-14, -68, 1722), (-8, -102, 1718), (-10, -110, 1690), (-16, -96, 1662)), 16, 7, "Hair"),
        # Crown top lift & natural volume sweeps (rounded, plush)
        (((-24, 30, 1744), (-6, -12, 1778), (34, -68, 1754), (56, -84, 1690)), 27, 10, "Hair"),
        (((-14, 52, 1744), (22, 24, 1774), (72, -12, 1746), (86, -4, 1688)), 26, 10, "Lock"),
        (((-10, 32, 1744), (-44, 22, 1774), (-80, -16, 1724), (-88, -12, 1682)), 26, 10, "Hair"),
        # Fuller rounded back volume sweeping down to clean tapered nape
        (((-8, 36, 1742), (4, 98, 1744), (32, 124, 1660), (16, 110, 1574)), 27, 11, "Hair"),
        (((10, 28, 1742), (-26, 98, 1748), (-44, 122, 1660), (-20, 108, 1578)), 27, 10, "Hair"),
        (((0, 48, 1736), (0, 114, 1716), (0, 126, 1640), (0, 108, 1564)), 25, 10, "Lock"),
    ):
        _lock(m, control, w, h, mat)
    for s in (-1, 1):
        for control, w, h, mat in (
            # Clean tapered sideburns wrapping smoothly in front of ears
            (((58, -16, 1722), (82, -40, 1704), (86, -42, 1660), (77, -26, 1602)), 18, 8, "Hair"),
            (((50, 4, 1738), (90, 2, 1724), (96, -24, 1678), (88, -10, 1636)), 20, 8, "Lock"),
            (((36, 10, 1748), (78, -32, 1736), (96, -32, 1686), (86, -32, 1648)), 16, 8, "Hair"),
            (((28, 24, 1746), (76, 52, 1746), (94, 12, 1682), (88, 6, 1640)), 21, 10, "Hair"),
            (((40, 48, 1734), (82, 54, 1720), (96, 26, 1674), (84, 14, 1628)), 23, 8, "Hair"),
            (((22, 62, 1732), (68, 88, 1712), (80, 64, 1658), (72, 56, 1598)), 24, 8, "Hair"),
            (((8, 68, 1726), (34, 114, 1706), (56, 98, 1644), (44, 86, 1570)), 25, 8, "Lock"),
        ):
            _lock(m, [(s * x, y, z) for x, y, z in control], w, h, mat)


def build_head(m, neck):
    """Extend the existing neck loop into the jaw, then add closed portrait details."""
    surface = _skin(m, neck)
    _features(m, surface)
    _hair(m)
