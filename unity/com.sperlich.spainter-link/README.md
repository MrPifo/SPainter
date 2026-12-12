# SPainter Link

Editor-only package for Unity 6 (URP 17).

1. Add the package: Package Manager > Add package from disk > `package.json`.
2. In SPainter, export into a folder inside `Assets` (File > Export Textures, then Quick Export).
3. The link sets import settings per map (sRGB, normal map, 16-bit height) and creates or updates one material per texture set.

Only the properties SPainter manages are changed on existing materials. Window > SPainter Link shows the manifests and can rebuild materials.
