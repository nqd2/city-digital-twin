"""Student portrait. All control points are in mm; -Y faces the viewer."""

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
            u = max(0, (t - a[0]) / (b[0] - a[0]))
            return tuple(x + (y - x) * u for x, y in zip(a[1:], b[1:]))
    return table[-1][1:]


# Height, cheek half-width, facial plane, occiput, nasal projection and width.
_PROFILE = (
    (1525, 48, 78, 59, 0, 10),
    (1531, 52, 84, 62, 0, 10),
    (1538, 55, 86, 65, 0, 10),
    (1547, 57, 85, 70, 0, 10),
    (1553, 58, 86, 74, 0, 10),
    (1560, 59, 87, 78, 0, 10),
    (1566, 60, 87, 81, 0, 10),
    (1575, 63, 85, 85, 0, 10),
    (1580, 67, 84, 88, 3, 6),
    (1585, 69, 84, 91, 14, 8),
    (1590, 71, 84, 94, 18, 9),
    (1595, 72, 85, 96, 16, 8),
    (1603, 73, 85, 98, 12, 7),
    (1613, 74, 85, 100, 9, 7),
    (1623, 74, 85, 101, 6, 8),
    (1632, 73, 85, 102, 5, 10),
    (1640, 73, 86, 102, 3, 13),
    (1648, 74, 86, 101, 1, 14),
    (1661, 75, 86, 98, 0, 14),
    (1677, 75, 84, 94, 0, 14),
    (1695, 71, 78, 86, 0, 14),
    (1714, 60, 65, 73, 0, 14),
    (1728, 45, 47, 55, 0, 14),
    (1738, 25, 24, 35, 0, 14),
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
        # A rounded jaw turning into a level chin. Neck to mandible, not a sphere on a tube.
        lift = max(0, (1615 - z) / 90) ** 1.3 * (19 * (1 - max(0, c) ** 3) + 14 * max(0, -c))
        mid = (back - front) * 0.5
        if c < 0:
            y = mid - c * (back - mid)
        else:
            power = 1.49 - 0.52 * exp(-(((z - 1530) / 32) ** 2))
            y = -front + (mid + front) * (1 - c) ** power

            def mound(cx, cz, rx, rz, x=x):
                return exp(-(((x - cx) / rx) ** 2) - ((z - cz) / rz) ** 2)

            y += c * (
                6 * mound(31, 1624, 23, 12)
                - 4 * mound(32, 1641, 26, 9)
                - 3 * mound(41, 1604, 20, 14)
                + 4 * mound(43, 1572, 18, 19)
                - 2.2 * mound(9, 1564, 18, 10)
                - 6 * mound(11, 1586, 5, 5)
                - nose * exp(-((x / bridge) ** 2))
            )
        points.append((x, y, z + lift))
    return points


def _skin(m, neck):
    rows = [_contour(*row) for row in _PROFILE]
    root = []
    for i in range(32):
        a = 2 * pi * i / 32
        root.append(_v(m, (51 * sin(a), 6 - 53 * cos(a), 1522 - 5 * cos(a)), {"Head": 0.58, "Neck": 0.42}))
    _join(m, neck, root, "Skin")
    prev = None
    for row in rows:
        ring = [_v(m, p) for p in row] + [_v(m, (-x, y, z)) for x, y, z in row[-2:0:-1]]
        if prev is None:
            # Zipper the denser front edge to the uniformly sampled throat by azimuth.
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
    _fan(m, prev, (0, 6, 1742), "Skin")

    # Drape small details on the *sampled* planes, including the eye socket hollows.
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
    """Tapered triangular cross-section; spine entries: x, depth, elevation, half width."""
    prev = None
    for x, y, z, w in spine[1:-1]:
        ring = [_v(m, (x, y, z - w)), _v(m, (x, y, z + w)), _v(m, (x, y + 2 * w + 1, z))]
        if prev is None:
            _fan(m, ring, spine[0][:3], material)
        else:
            _join(m, prev, ring, material)
        prev = ring
    _fan(m, prev, spine[-1][:3], material)


def _eye(m, side, surface):
    def point(u, v):
        x = side * (31.5 + 17.8 * u)
        z = 1622 + 2.1 * u + v
        y = surface(x, z) - 0.8 - 3.1 * max(0, 1 - u * u - (v / 7.8) ** 2)
        return x, y, z

    def lid(u, top):
        return (7.25 if top else -5.5) * (1 - u * u) ** 0.78

    # Continuous iris, limbus and sclera. Clip the iris at both eyelids.
    prev = None
    for radius, mat in ((4.65, "Ink"), (7.4, "Iris"), (8.35, "Ink"), (18, "Ivory")):
        ring = []
        for i in range(24):
            a = 2 * pi * i / 24
            u = cos(a)
            v = lid(u, sin(a) > 0)
            dist = sqrt((17.8 * u) ** 2 + v * v)
            k = min(radius / dist, {4.65: 0.77, 7.4: 0.91, 8.35: 0.99, 18: 1}[radius])
            ring.append(_v(m, point(k * u - 0.055 * (1 - k), k * v + 0.85 * (1 - k))))
        if prev is None:
            _fan(m, ring, point(0, 0), mat)
        else:
            _join(m, prev, ring, mat)
        prev = ring
    _fan(m, prev, (side * 31.5, -72, 1622), "Ivory")
    for top in (True, False):
        path = []
        for i in range(13):
            u = -1 + i / 6
            v = lid(u, top)
            x, y, z = point(u, v)
            w = (0.65 + 0.95 * (1 + u) / 2) if top else 0.5
            path.append((x, y - 0.65, z + (0.4 if top else -0.1), w))
        if top:
            path.append((side * 53, surface(53, 1627) - 1, 1627, 0))
        _ribbon(m, path, "Ink" if top else "Ear")
    for dx, dz, r in ((-2.6, 2.55, 1.5), (2.7, -2.25, 0.62)):
        x, y, z = point(side * dx / 17.8, dz)
        ring = [_v(m, (x + r * cos(i * pi / 4), y - 0.74, z + r * sin(i * pi / 4))) for i in range(8)]
        _fan(m, ring, (x, y - 1, z), "Glint")
        _fan(m, ring, (x, y + 1, z), "Glint")
    brow = [
        (11, 1638, 0),
        (15, 1639, 2.3),
        (23, 1641, 2.9),
        (34, 1644, 2.55),
        (41, 1644, 2.1),
        (48, 1642, 1.35),
        (55, 1638, 0),
    ]
    path = []
    for x, z, w in brow:
        z += side * 1.15 * sin((x - 11) * pi / 44)
        path.append((side * x, surface(x, z) - 1.25, z, w))
    _ribbon(m, path, "Ink")


def _features(m, surface):
    for s in (-1, 1):
        _eye(m, s, surface)
        _ribbon(
            m,
            [
                (s * x, surface(x, z) - 0.85, z, w)
                for x, z, w in ((6, 1584, 0), (8, 1584, 0.75), (11, 1585, 0.82), (13.5, 1586, 0))
            ],
            "Lips",
        )
        # Ear: raised outer helix folding down into a recessed concha.
        prev = None
        for depth, scale, mat in (
            (-6, 0.65, "Skin"),
            (0, 1, "Skin"),
            (6, 0.95, "Skin"),
            (7, 0.76, "Skin"),
            (3, 0.6, "Ear"),
            (2, 0.32, "Ear"),
        ):
            ring = []
            for i in range(14):
                a = 2 * pi * i / 14
                v = scale * sin(a)
                u = scale * cos(a) * (1 + 0.22 * v)
                ring.append(
                    _v(
                        m,
                        (
                            s * (74 + u * 9 + v * 4 + depth * 0.82),
                            2 + u * 13 + v * 5 - depth * 0.65,
                            1606 + v * 27,
                        ),
                    )
                )
            if prev is None:
                _fan(m, ring, (s * 65, 6, 1606), mat)
            else:
                _join(m, prev, ring, mat)
            prev = ring
        _fan(m, prev, (s * 78, -2, 1604), "Ear")
        # Fold of the antihelix, inside the ear; not a flat inset disc.
        _lock(
            m,
            [(s * 76, -1, 1593), (s * 83, 8, 1605), (s * 79, 3, 1612), (s * 76, -8, 1612)],
            2.9,
            2.4,
            "Skin",
        )
    # Gentle asymmetric smile and cupid's bow.
    for mat, offset, depth, width in (("Lips", 0, 1.35, 1.65), ("Ink", -0.25, 2.05, 0.56)):
        path = []
        for j in range(-8, 9):
            t = j / 8
            z = 1560 + 3.15 * t * t + 0.7 * t + 0.38 * cos(t * 2 * pi) + offset
            w = width * (1 - 0.65 * t * t)
            path.append((t * 22.5, surface(t * 22.5, z) - depth, z, w))
        _ribbon(m, path, mat)


# Hairline around the temple, above the ear and down to the nape.
_HAIRLINE = (
    (0, 1692),
    (20, 1694),
    (40, 1681),
    (50, 1669),
    (60, 1660),
    (70, 1620),
    (80, 1634),
    (90, 1636),
    (100, 1630),
    (110, 1603),
    (120, 1585),
    (150, 1572),
    (180, 1568),
)
_CAP = (
    (1560, 56, 78, 87),
    (1580, 68, 84, 95),
    (1610, 76, 87, 105),
    (1640, 79, 89, 107),
    (1665, 81, 93, 104),
    (1680, 82, 94, 101),
    (1700, 79, 90, 94),
    (1720, 69, 78, 82),
    (1736, 54, 60, 65),
    (1746, 39, 44, 47),
    (1752, 21, 25, 28),
    (1755, 0, 0, 0),
)


def _crop(m):
    prev = None
    for t in (0, 0.10, 0.21, 0.34, 0.48, 0.61, 0.72, 0.81, 0.89, 0.95, 0.985):
        ring = []
        for i in range(36):
            a = i * pi / 18
            (bottom,) = _sample(_HAIRLINE, min(i, 36 - i) * 10)
            z = bottom + (1755 - bottom) * t
            w, front, back = _sample(_CAP, z)
            c = cos(a)
            mid = (back - front) * 0.5
            y = mid - c * (back - mid) if c < 0 else -front + (mid + front) * (1 - c) ** 1.42
            x = sin(a) * w
            ring.append(_v(m, (x + 6 * t * t, y + 4 * t * t, z)))
        if prev is None:
            _fan(m, ring, (0, 5, 1648), "Hair")
        else:
            _join(m, prev, ring, "Hair")
        prev = ring
    _fan(m, prev, (6, 4, 1755), "Hair")


def _lock(m, points, width, depth, mat="Hair"):
    a, b, c, d = map(Vector, points)
    prev = None
    for t, size in ((0.14, 0.75), (0.32, 1), (0.51, 0.92), (0.69, 0.66), (0.83, 0.38), (0.93, 0.15)):
        u = 1 - t
        center = u**3 * a + 3 * u * u * t * b + 3 * u * t * t * c + t**3 * d
        # Lift the crest without opening the base of the fringe.
        center.z += 1.425 * max(0, min(1, (center.z - 1720) / 30))
        tangent = (u * u * (b - a) + 2 * u * t * (c - b) + t * t * (d - c)).normalized()
        across = tangent.cross(center - Vector((0, 4, 1640))).normalized()
        out = across.cross(tangent)
        center -= out * (1 - t) * 3.8
        ring = [
            _v(m, center + size * (width * x * across + depth * y * out))
            for x, y in ((-1, 0), (-0.64, 0.57), (0.08, 1), (0.76, 0.47), (1, 0), (0.22, -0.9))
        ]
        if prev is None:
            _fan(m, ring, a, mat)
        else:
            _join(m, prev, ring, mat)
        prev = ring
    _fan(m, prev, d, mat)


def _hair(m):
    _crop(m)
    # Broad, overlapping banks from an off-centre part. Stagger the tips and
    # expose the brow in the gap rather than cutting a horizontal fringe.
    for control, w, h, mat in (
        (((-29, -42, 1721), (-64, -71, 1728), (-81, -59, 1688), (-72, -37, 1644)), 20, 10, "Hair"),
        (((-17, -52, 1722), (-33, -92, 1736), (-70, -89, 1681), (-59, -60, 1657)), 18, 10, "Hair"),
        (((-19, -61, 1715), (-25, -96, 1721), (-54, -101, 1686), (-56, -78, 1653)), 12, 6, "Lock"),
        (((-14, -70, 1717), (-21, -98, 1718), (-49, -102, 1683), (-50, -86, 1647)), 6, 4, "Hair"),
        (((-19, -67, 1718), (-23, -93, 1719), (-29, -102, 1681), (-45, -91, 1665)), 11, 7, "Hair"),
        (((-13, -64, 1715), (-7, -87, 1714), (-14, -107, 1684), (-23, -94, 1670)), 9, 5, "Hair"),
        (((-15, -48, 1723), (20, -97, 1747), (74, -68, 1710), (79, -27, 1659)), 22, 12, "Hair"),
        (((-16, -56, 1725), (17, -94, 1742), (76, -99, 1694), (62, -78, 1649)), 21, 10, "Lock"),
        (((-17, -65, 1723), (9, -95, 1734), (59, -110, 1692), (53, -86, 1656)), 19, 9, "Hair"),
        (((-21, -63, 1723), (2, -112, 1725), (50, -116, 1696), (35, -96, 1647)), 14, 8, "Hair"),
        (((-19, -63, 1714), (-4, -106, 1711), (24, -119, 1684), (14, -98, 1660)), 13, 7, "Lock"),
        (((-18, -70, 1717), (2, -119, 1729), (31, -114, 1683), (27, -97, 1658)), 6, 5, "Hair"),
        (((-12, -63, 1729), (22, -99, 1746), (61, -114, 1698), (47, -93, 1666)), 8, 5, "Lock"),
        (((-14, -68, 1718), (-3, -105, 1715), (9, -113, 1688), (-4, -99, 1672)), 10, 6, "Hair"),
        (((-23, 31, 1734), (-7, -12, 1771), (33, -67, 1750), (50, -80, 1691)), 24, 9, "Hair"),
        (((-14, 51, 1734), (20, 26, 1768), (68, -10, 1743), (79, -3, 1692)), 22, 8, "Lock"),
        (((-8, 32, 1735), (-41, 22, 1767), (-75, -17, 1722), (-80, -13, 1687)), 23, 9, "Hair"),
        (((-8, 36, 1732), (2, 93, 1736), (29, 119, 1659), (16, 105, 1589)), 24, 10, "Hair"),
        (((11, 28, 1732), (-24, 91, 1740), (-42, 117, 1660), (-18, 103, 1604)), 23, 8, "Hair"),
    ):
        _lock(m, control, w, h, mat)
    for s in (-1, 1):
        for control, w, h, mat in (
            (((55, -15, 1716), (78, -40, 1700), (79, -44, 1661), (71, -32, 1614)), 16, 7, "Hair"),
            (((46, 3, 1733), (86, 2, 1720), (91, -24, 1676), (82, -13, 1641)), 18, 7, "Lock"),
            (((34, 8, 1743), (74, -34, 1734), (93, -31, 1686), (82, -36, 1654)), 13, 8, "Hair"),
            (((26, 23, 1739), (72, 49, 1741), (88, 11, 1680), (83, 4, 1647)), 18, 9, "Hair"),
            (((38, 45, 1728), (78, 50, 1715), (89, 26, 1672), (78, 15, 1636)), 21, 7, "Hair"),
            (((21, 59, 1725), (64, 83, 1707), (75, 62, 1659), (67, 59, 1610)), 22, 7, "Hair"),
            (((6, 65, 1718), (32, 109, 1701), (53, 96, 1647), (42, 86, 1582)), 23, 7, "Lock"),
        ):
            _lock(m, [(s * x, y, z) for x, y, z in control], w, h, mat)


def build_head(m, neck):
    """Extend the existing neck loop into the jaw, then add closed portrait details."""
    surface = _skin(m, neck)
    _features(m, surface)
    _hair(m)
