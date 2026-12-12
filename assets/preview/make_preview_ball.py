"""
Generates the default preview mesh (PreviewBall.obj): a ball whose front is turned into stepped rings with a
blind hole, made as a lathe around +Z. Soft bevels on every edge, analytic normals, non-overlapping UV islands.
Run: python make_preview_ball.py  (writes next to this script). Replace the OBJ with any mesh to change the default.
"""
import math, os

SEG = 128          # steps around the axis
BEVEL = 0.014      # edge rounding radius
BEVEL_STEPS = 4
MAT = "Default"

# Profile (r, z) from the back pole to the hole bottom. Sharp corners get rounded below.
def sphere_arc(z_end, steps=48):
    a_end = math.acos(z_end)
    return [(math.sin(a), math.cos(a)) for a in (math.pi - (math.pi - a_end) * i / steps for i in range(steps + 1))]

arc = sphere_arc(0.12)
r0 = arc[-1][0]
corners = [
    (r0, 0.12), (0.90, 0.12), (0.90, 0.19), (0.955, 0.19), (0.955, 0.34),
    (0.79, 0.34), (0.79, 0.39), (0.835, 0.39), (0.835, 0.53),
    (0.63, 0.53), (0.63, 0.60), (0.19, 0.60), (0.19, 0.20), (0.0, 0.20),
]

def norm(x, y):
    l = math.hypot(x, y)
    return (x / l, y / l)

def seg_normal(a, b):
    # Outward normal of a profile segment walking back -> front (left side in (r, z)).
    t = norm(b[0] - a[0], b[1] - a[1])
    return (t[1], -t[0])

# Profile samples: (r, z, nr, nz, arclen). Sphere arc smooth, then corners rounded with arcs.
samples = []
for (r, z) in arc:
    samples.append((r, z, r, z))
pts = [arc[-2]] + corners
for i in range(1, len(pts) - 1):
    a, b, c = pts[i - 1], pts[i], pts[i + 1]
    n1, n2 = seg_normal(a, b), seg_normal(b, c)
    if i == 1:
        continue  # the sphere already ends at this corner; it gets rounded via the next segment only
    d1 = norm(b[0] - a[0], b[1] - a[1]); d2 = norm(c[0] - b[0], c[1] - b[1])
    p0 = (b[0] - d1[0] * BEVEL, b[1] - d1[1] * BEVEL)
    p1 = (b[0] + d2[0] * BEVEL, b[1] + d2[1] * BEVEL)
    for k in range(BEVEL_STEPS + 1):
        t = k / BEVEL_STEPS
        # quadratic Bezier through the corner, normals blended
        q = ((1 - t) ** 2 * p0[0] + 2 * (1 - t) * t * b[0] + t * t * p1[0],
             (1 - t) ** 2 * p0[1] + 2 * (1 - t) * t * b[1] + t * t * p1[1])
        n = norm((1 - t) * n1[0] + t * n2[0], (1 - t) * n1[1] + t * n2[1])
        samples.append((q[0], q[1], n[0], n[1]))
last = corners[-1]
samples.append((last[0], last[1], 0.0, 1.0))

# Rows with explicit normals; the sphere end corner keeps a hard edge (duplicate row with the flat normal).
rows = []
for i, (r, z, nr, nz) in enumerate(samples):
    rows.append((max(r, 0.0), z, nr, nz))
# insert hard edge at sphere end: copy last sphere row with the first flat segment's normal
sphere_end = len(arc) - 1
fn = seg_normal(corners[0], corners[1])
rows.insert(sphere_end + 1, (rows[sphere_end][0], rows[sphere_end][1], fn[0], fn[1]))

# Islands: split rows into chunks; chunk breaks at the hard edge and between corner arcs (middle of flat parts).
def is_flat(nr, nz): return abs(nz) > 0.9
chunks, cur = [], [rows[0]]
for i in range(1, len(rows)):
    prev, row = rows[i - 1], rows[i]
    hard = (prev[0] == row[0] and prev[1] == row[1])
    kind_change = is_flat(prev[2], prev[3]) != is_flat(row[2], row[3]) and abs(row[3]) > 0.99 or abs(prev[3]) > 0.99 and abs(row[3]) < 0.01
    if hard:
        chunks.append(cur); cur = [row]; continue
    cur.append(row)
    # end a chunk after a fully flat or fully cylindrical row, start the next one there (shared row = seam)
    if (abs(row[3]) > 0.999 or abs(row[2]) > 0.999) and len(cur) > 2 and i + 1 < len(rows) and (abs(rows[i + 1][3]) < 0.999 and abs(rows[i + 1][2]) < 0.999):
        chunks.append(cur); cur = [row]
chunks.append(cur)

# Back cap: split the sphere chunk at z = -0.75 into a planar disk and a strip.
sphere = chunks[0]
cut = next(i for i, rw in enumerate(sphere) if rw[1] > -0.75)
chunks = [sphere[:cut + 1], sphere[cut:]] + chunks[1:]

verts, uvs, normals, faces = [], [], [], []
islands = []  # (w, h, list of (vertex index, local u, local v))

def add_vertex(r, z, nr, nz, ang):
    c, s = math.cos(ang), math.sin(ang)
    verts.append((r * c, r * s, z)); normals.append((nr * c, nr * s, nz))
    return len(verts) - 1

def planar_island(chunk):
    idx, loc = [], []
    grid = []
    for (r, z, nr, nz) in chunk:
        row = []
        for j in range(SEG + 1):
            a = 2 * math.pi * j / SEG
            vi = add_vertex(r, z, nr, nz, a)
            row.append(vi); loc.append((vi, r * math.cos(a), r * math.sin(a)))
        grid.append(row)
    quads(grid)
    us = [l[1] for l in loc]; vs = [l[2] for l in loc]
    islands.append((max(us) - min(us), max(vs) - min(vs), [(i, u - min(us), v - min(vs)) for i, u, v in loc]))

def strip_islands(chunk):
    # arc length down the chunk
    s = [0.0]
    for k in range(1, len(chunk)):
        s.append(s[-1] + math.hypot(chunk[k][0] - chunk[k - 1][0], chunk[k][1] - chunk[k - 1][1]))
    rmax = max(r for r, *_ in chunk)
    pieces = max(1, math.ceil(2 * math.pi * rmax / 1.6))
    per = SEG // pieces if SEG % pieces == 0 else None
    while per is None:
        pieces += 1
        per = SEG // pieces if SEG % pieces == 0 else None
    for p in range(pieces):
        grid, loc = [], []
        ac = 2 * math.pi * (p + 0.5) / pieces
        for k, (r, z, nr, nz) in enumerate(chunk):
            row = []
            for j in range(p * per, (p + 1) * per + 1):
                a = 2 * math.pi * j / SEG
                vi = add_vertex(r, z, nr, nz, a)
                row.append(vi); loc.append((vi, (a - ac) * r, s[k]))
            grid.append(row)
        quads(grid)
        us = [l[1] for l in loc]; vs = [l[2] for l in loc]
        islands.append((max(us) - min(us), max(vs) - min(vs), [(i, u - min(us), v - min(vs)) for i, u, v in loc]))

def quads(grid):
    for k in range(len(grid) - 1):
        for j in range(len(grid[k]) - 1):
            a, b, c, d = grid[k][j], grid[k][j + 1], grid[k + 1][j + 1], grid[k + 1][j]
            # skip degenerate triangles at the poles
            if verts[a] != verts[b]: faces.append((a, b, c))
            if verts[c] != verts[d]: faces.append((a, c, d))

for ch in chunks:
    flat = all(abs(nz) > 0.7 for (_, _, _, nz) in ch) and len(ch) > 1 and (max(r for r, *_ in ch) - min(r for r, *_ in ch)) > (max(z for _, z, *_ in ch) - min(z for _, z, *_ in ch))
    (planar_island if flat or ch is chunks[0] else strip_islands)(ch)

# Shelf packing into a square, padding in UV units.
PAD = 0.006
order = sorted(range(len(islands)), key=lambda i: -islands[i][1])
def pack(width):
    x = y = shelf = 0.0; place = {}
    for i in order:
        w, h, _ = islands[i]
        if x + w > width: x = 0; y += shelf + PAD * width; shelf = 0
        place[i] = (x, y); x += w + PAD * width; shelf = max(shelf, h)
    return place, y + shelf
area = sum(w * h for w, h, _ in islands)
width = math.sqrt(area) * 1.05
while True:
    place, height = pack(width)
    if height <= width: break
    width *= 1.02
scale = 1.0 / (width * (1 + PAD))
uvs = [None] * len(verts)
for i, (w, h, loc) in enumerate(islands):
    ox, oy = place[i]
    for vi, u, v in loc:
        uvs[vi] = ((ox + u) * scale + PAD * 0.5, (oy + v) * scale + PAD * 0.5)

here = os.path.dirname(os.path.abspath(__file__))
with open(os.path.join(here, "PreviewBall.mtl"), "w") as f:
    f.write(f"newmtl {MAT}\nKd 0.5 0.5 0.5\n")
with open(os.path.join(here, "PreviewBall.obj"), "w") as f:
    f.write("# SPainter default preview mesh (generated by make_preview_ball.py)\nmtllib PreviewBall.mtl\no PreviewBall\n")
    for v in verts: f.write("v %.6f %.6f %.6f\n" % v)
    for t in uvs: f.write("vt %.6f %.6f\n" % t)
    for n in normals: f.write("vn %.6f %.6f %.6f\n" % n)
    f.write(f"usemtl {MAT}\ns 1\n")
    for a, b, c in faces: f.write(f"f {a+1}/{a+1}/{a+1} {b+1}/{b+1}/{b+1} {c+1}/{c+1}/{c+1}\n")
print(f"{len(verts)} vertices, {len(faces)} triangles, {len(islands)} UV islands")
