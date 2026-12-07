using Godot;

namespace DeadGround.Client;

/// <summary>
/// Builds organic European conifer (spruce/pine), deciduous (birch/oak), splintered stump,
/// and low understory meshes for MultiMesh woodland rendering.
/// Vertex channels:
///   COLOR.rgb = baked structural AO and vertical light gradient
///   COLOR.a   = 0.0 for trunk/branches (bark), 1.0 for alpha-cutout foliage cards
///   UV        = texture coordinates for branch frond / leaf cluster alpha-cutout cards
///   UV2.x     = cluster/bough seed in [0, 1] for staggered combat defoliation
///   UV2.y     = normalized tier height in [0, 1]
/// </summary>
internal static class TreeMeshBuilder
{
    public const float ConiferHeight = 13.0f;
    public const float DeciduousHeight = 8.5f;

    private sealed class MeshCollector
    {
        public readonly List<Vector3> Verts = new(384);
        public readonly List<Vector3> Norms = new(384);
        public readonly List<Color> Colors = new(384);
        public readonly List<Vector2> Uvs = new(384);
        public readonly List<Vector2> Uv2s = new(384);
        public readonly List<int> Indices = new(768);

        public void AddSmoothTriangle(
            Vector3 a, Vector3 b, Vector3 c,
            Vector3 na, Vector3 nb, Vector3 nc,
            Color ca, Color cb, Color cc,
            Vector2 uva, Vector2 uvb, Vector2 uvc,
            Vector2 uv2a, Vector2 uv2b, Vector2 uv2c)
        {
            int idx = Verts.Count;
            Verts.Add(a);
            Verts.Add(b);
            Verts.Add(c);
            Norms.Add(na);
            Norms.Add(nb);
            Norms.Add(nc);
            Colors.Add(ca);
            Colors.Add(cb);
            Colors.Add(cc);
            Uvs.Add(uva);
            Uvs.Add(uvb);
            Uvs.Add(uvc);
            Uv2s.Add(uv2a);
            Uv2s.Add(uv2b);
            Uv2s.Add(uv2c);
            Indices.Add(idx);
            Indices.Add(idx + 1);
            Indices.Add(idx + 2);
        }

        public void AddTaperedLimb(
            Vector3 start,
            Vector3 end,
            float radiusBottom,
            float radiusTop,
            int sides,
            Color colBottom,
            Color colTop,
            float clusterU)
        {
            Vector3 axis = end - start;
            float len = axis.Length();
            if (len < 1e-4f) return;
            Vector3 dir = axis / len;
            Vector3 refAxis = MathF.Abs(dir.Y) < 0.95f ? Vector3.Up : Vector3.Right;
            Vector3 right = dir.Cross(refAxis).Normalized();
            Vector3 fwd = right.Cross(dir).Normalized();

            Vector3[] botRing = new Vector3[sides];
            Vector3[] topRing = new Vector3[sides];
            Vector3[] ringNorms = new Vector3[sides];
            for (int i = 0; i < sides; i++)
            {
                float angle = i * (MathF.Tau / sides);
                float ca = MathF.Cos(angle);
                float sa = MathF.Sin(angle);
                Vector3 radial = right * ca + fwd * sa;
                Vector3 botPt = start + radial * radiusBottom;
                // Keep ground-anchored trunk root rings flush with Y = 0 even on gently leaning trunks
                if (start.Y >= 0f && botPt.Y < 0f) botPt.Y = 0f;
                botRing[i] = botPt;
                topRing[i] = end + radial * radiusTop;
                ringNorms[i] = radial.Normalized();
            }

            Vector2 uv2Bot = new(clusterU, 0f);
            Vector2 uv2Top = new(clusterU, 1f);
            for (int i = 0; i < sides; i++)
            {
                int next = (i + 1) % sides;
                float u0 = i / (float)sides;
                float u1 = (i + 1) / (float)sides;
                Vector2 uvB0 = new(u0, 0f);
                Vector2 uvB1 = new(u1, 0f);
                Vector2 uvT0 = new(u0, 1f);
                Vector2 uvT1 = new(u1, 1f);

                AddSmoothTriangle(
                    botRing[i], topRing[i], topRing[next],
                    ringNorms[i], ringNorms[i], ringNorms[next],
                    colBottom, colTop, colTop,
                    uvB0, uvT0, uvT1,
                    uv2Bot, uv2Top, uv2Top);
                AddSmoothTriangle(
                    botRing[i], topRing[next], botRing[next],
                    ringNorms[i], ringNorms[next], ringNorms[next],
                    colBottom, colTop, colBottom,
                    uvB0, uvT1, uvB1,
                    uv2Bot, uv2Top, uv2Bot);
            }
        }

        /// <summary>
        /// Adds a lightweight 2-triangle drooping foliage bough card with soft outward-upward canopy normals.
        /// Stem base maps to UV (0..1, 1.0); outer feathery frond tip maps to UV (0..1, 0.0).
        /// </summary>
        public void AddCurvedBoughCard(
            Vector3 basePos,
            Vector3 outDir,
            Vector3 sideDir,
            float length,
            float halfWidth,
            float droop,
            float vFoldLift,
            Vector3 canopyCenter,
            float aoInner,
            float aoOuter,
            float clusterU,
            float tierT,
            float maxY)
        {
            Vector3 upDir = sideDir.Cross(outDir).Normalized();
            if (upDir.Y < 0f) upDir = -upDir;

            Vector3 ClampY(Vector3 p) => new(p.X, MathF.Min(maxY, MathF.Max(0.15f, p.Y)), p.Z);

            // Base edge near trunk, outer edge drooping organically; 2 triangles preserve full alpha-cutout silhouette at 4x lower vertex/triangle cost
            Vector3 bL = ClampY(basePos - sideDir * (halfWidth * 0.82f) + upDir * (vFoldLift * 0.35f));
            Vector3 bR = ClampY(basePos + sideDir * (halfWidth * 0.82f) + upDir * (vFoldLift * 0.35f));

            Vector3 tipCenter = basePos + outDir * length - Vector3.Up * droop;
            Vector3 tL = ClampY(tipCenter - sideDir * (halfWidth * 0.92f));
            Vector3 tR = ClampY(tipCenter + sideDir * (halfWidth * 0.92f));

            Vector3 CanopyNorm(Vector3 p)
            {
                Vector3 d = p - canopyCenter;
                return new Vector3(d.X * 0.85f, MathF.Max(0.42f, d.Y * 0.55f + 1.35f), d.Z * 0.85f).Normalized();
            }

            Color cB = new(aoInner, aoInner, aoInner, 1f);
            Color cT = new(aoOuter, aoOuter, aoOuter, 1f);
            Vector2 uv2 = new(clusterU, tierT);

            AddQuadSplit(
                bL, bR, tR, tL,
                CanopyNorm(bL), CanopyNorm(bR), CanopyNorm(tR), CanopyNorm(tL),
                cB, cB, cT, cT,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f), new Vector2(0f, 0f),
                uv2);
        }

        /// <summary>
        /// Adds a lightweight 2-triangle canopy leaf-cluster card centered at centerPos with arbitrary 3D orientation.
        /// </summary>
        public void AddLeafClusterCard(
            Vector3 centerPos,
            Vector3 axisU,
            Vector3 axisV,
            float halfW,
            float halfH,
            float cupDepth,
            Vector3 canopyCenter,
            float aoCenter,
            float aoEdge,
            float clusterU,
            float tierT,
            float maxY)
        {
            Vector3 faceDir = axisU.Cross(axisV).Normalized();
            if (faceDir.Dot(centerPos - canopyCenter) < 0f) faceDir = -faceDir;

            Vector3 ClampY(Vector3 p) => new(p.X, MathF.Min(maxY, MathF.Max(0.4f, p.Y)), p.Z);

            // Subtle diagonal bow gives 3D volume across the quad with only 2 triangles
            Vector3 p00 = ClampY(centerPos - axisU * halfW - axisV * halfH + faceDir * (cupDepth * 0.45f));
            Vector3 p10 = ClampY(centerPos + axisU * halfW - axisV * halfH - faceDir * (cupDepth * 0.25f));
            Vector3 p11 = ClampY(centerPos + axisU * halfW + axisV * halfH + faceDir * (cupDepth * 0.45f));
            Vector3 p01 = ClampY(centerPos - axisU * halfW + axisV * halfH - faceDir * (cupDepth * 0.25f));

            Vector3 CanopyNorm(Vector3 p)
            {
                Vector3 d = p - canopyCenter;
                return new Vector3(d.X * 0.90f, MathF.Max(0.35f, d.Y * 0.72f + 1.05f), d.Z * 0.90f).Normalized();
            }

            Color cLow = new(aoCenter, aoCenter, aoCenter, 1f);
            Color cHi = new(aoEdge, aoEdge, aoEdge, 1f);
            Vector2 uv2 = new(clusterU, tierT);

            AddQuadSplit(
                p00, p10, p11, p01,
                CanopyNorm(p00), CanopyNorm(p10), CanopyNorm(p11), CanopyNorm(p01),
                cLow, cLow, cHi, cHi,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f), new Vector2(0f, 0f),
                uv2);
        }

        private void AddQuadSplit(
            Vector3 a, Vector3 b, Vector3 c, Vector3 d,
            Vector3 na, Vector3 nb, Vector3 nc, Vector3 nd,
            Color ca, Color cb, Color cc, Color cd,
            Vector2 uva, Vector2 uvb, Vector2 uvc, Vector2 uvd,
            Vector2 uv2)
        {
            AddSmoothTriangle(a, b, c, na, nb, nc, ca, cb, cc, uva, uvb, uvc, uv2, uv2, uv2);
            AddSmoothTriangle(a, c, d, na, nc, nd, ca, cc, cd, uva, uvc, uvd, uv2, uv2, uv2);
        }

        public ArrayMesh ToArrayMesh()
        {
            using Godot.Collections.Array arrays = new();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = Verts.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = Norms.ToArray();
            arrays[(int)Mesh.ArrayType.Color] = Colors.ToArray();
            arrays[(int)Mesh.ArrayType.TexUV] = Uvs.ToArray();
            arrays[(int)Mesh.ArrayType.TexUV2] = Uv2s.ToArray();
            arrays[(int)Mesh.ArrayType.Index] = Indices.ToArray();

            ArrayMesh mesh = new();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            return mesh;
        }
    }

    /// <summary>
    /// Builds a 13.0 m European Norway spruce / pine with flared bark trunk, 7 rugged skeletal branch stubs,
    /// and 6 layered tiers of feathery alpha-cutout curved bough fronds (base Y = 0.0, crown tip Y = 13.0).
    /// </summary>
    public static ArrayMesh BuildConiferMesh()
    {
        MeshCollector mc = new();

        // 1. Sturdy tapered bark trunk (COLOR.a = 0.0) with flared roots
        Color barkRoot = new(0.62f, 0.58f, 0.55f, 0.0f);
        Color barkMid = new(0.92f, 0.90f, 0.88f, 0.0f);
        Color barkTop = new(0.78f, 0.76f, 0.74f, 0.0f);

        mc.AddTaperedLimb(new Vector3(0f, 0.0f, 0f), new Vector3(0.04f, 3.8f, -0.02f), 0.52f, 0.34f, 6, barkRoot, barkMid, 0.0f);
        mc.AddTaperedLimb(new Vector3(0.04f, 3.8f, -0.02f), new Vector3(-0.03f, 8.4f, 0.03f), 0.34f, 0.19f, 5, barkMid, barkMid, 0.0f);
        mc.AddTaperedLimb(new Vector3(-0.03f, 8.4f, 0.03f), new Vector3(0f, 12.2f, 0f), 0.19f, 0.06f, 4, barkMid, barkTop, 0.0f);

        // 7 crooked skeletal limbs along the trunk so defoliated/burned trees leave a grim dead-wood silhouette
        (Vector3 Start, Vector3 End, float R0, float R1)[] stubs =
        [
            (new Vector3(0f, 2.2f, 0f), new Vector3(1.55f, 1.85f, 0.55f), 0.13f, 0.035f),
            (new Vector3(0f, 3.3f, 0f), new Vector3(-1.35f, 3.05f, 0.92f), 0.12f, 0.035f),
            (new Vector3(0f, 4.5f, 0f), new Vector3(0.45f, 4.40f, -1.48f), 0.11f, 0.030f),
            (new Vector3(0f, 5.8f, 0f), new Vector3(-1.25f, 5.95f, -0.62f), 0.10f, 0.028f),
            (new Vector3(0f, 7.1f, 0f), new Vector3(1.12f, 7.35f, -0.45f), 0.09f, 0.025f),
            (new Vector3(0f, 8.4f, 0f), new Vector3(-0.42f, 8.75f, 0.98f), 0.08f, 0.022f),
            (new Vector3(0f, 9.6f, 0f), new Vector3(0.58f, 9.95f, 0.42f), 0.065f, 0.020f),
        ];
        foreach (var s in stubs)
        {
            mc.AddTaperedLimb(s.Start, s.End, s.R0, s.R1, 4, barkMid, barkTop, 0.0f);
        }

        // 2. Layered drooping feathery spruce bough frond cards (COLOR.a = 1.0; 29 wide cards = 58 foliage tris)
        Vector3 canopyCenter = new(0f, 5.4f, 0f);
        (float BaseY, int Count, float Length, float HalfW, float Droop, float PitchUp, float YawOff, float TierT)[] whorls =
        [
            (2.45f, 6, 4.75f, 2.40f, 1.28f, -0.04f, 0.05f, 0.08f),
            (4.35f, 6, 4.20f, 2.20f, 1.10f, 0.01f, 0.55f, 0.28f),
            (6.25f, 5, 3.55f, 1.96f, 0.90f, 0.07f, 1.08f, 0.48f),
            (8.10f, 5, 2.75f, 1.64f, 0.66f, 0.14f, 1.64f, 0.70f),
            (9.80f, 4, 1.85f, 1.24f, 0.36f, 0.24f, 2.24f, 0.88f),
        ];

        int cardSeq = 0;
        for (int w = 0; w < whorls.Length; w++)
        {
            var wh = whorls[w];
            // Balanced AO keeps lower needles richly readable instead of crushing into black silhouettes
            float aoInner = 0.84f + wh.TierT * 0.10f;
            float aoOuter = 1.04f + wh.TierT * 0.06f;

            for (int i = 0; i < wh.Count; i++)
            {
                float yaw = wh.YawOff + i * (MathF.Tau / wh.Count) + MathF.Sin(w * 2.3f + i * 1.7f) * 0.12f;
                float asym = 0.90f + 0.18f * MathF.Sin(yaw * 2.0f + w * 1.9f);
                Vector3 horiz = new(MathF.Cos(yaw), 0f, MathF.Sin(yaw));
                Vector3 side = new(-MathF.Sin(yaw), 0f, MathF.Cos(yaw));
                Vector3 outDir = (horiz + Vector3.Up * wh.PitchUp).Normalized();
                float yJitter = MathF.Sin(i * 2.7f + w) * 0.22f;
                Vector3 basePos = horiz * 0.10f + Vector3.Up * (wh.BaseY + yJitter);
                float clusterU = ((cardSeq++ * 7) % 19) / 19.0f;

                mc.AddCurvedBoughCard(
                    basePos,
                    outDir,
                    side,
                    wh.Length * asym,
                    wh.HalfW * asym,
                    wh.Droop * asym,
                    vFoldLift: 0.42f * (1f - wh.TierT * 0.35f),
                    canopyCenter,
                    aoInner,
                    aoOuter,
                    clusterU,
                    wh.TierT,
                    ConiferHeight);
            }
        }

        // 3. Angled upper spruce crown whorl reaching Y = 13.0 m seamlessly (no bright vertical spire candle)
        for (int s = 0; s < 3; s++)
        {
            float yaw = s * (MathF.Tau / 3.0f) + 0.40f;
            Vector3 horiz = new(MathF.Cos(yaw), 0f, MathF.Sin(yaw));
            Vector3 side = new(-MathF.Sin(yaw), 0f, MathF.Cos(yaw));
            Vector3 outDir = (horiz * 0.36f + Vector3.Up * 0.93f).Normalized();
            float clusterU = ((cardSeq++ * 7) % 19) / 19.0f;

            mc.AddCurvedBoughCard(
                new Vector3(0f, 10.55f, 0f),
                outDir,
                side,
                length: (ConiferHeight - 10.55f) / 0.93f,
                halfWidth: 1.05f,
                droop: 0.05f,
                vFoldLift: 0.12f,
                canopyCenter,
                aoInner: 0.62f,
                aoOuter: 0.68f,
                clusterU,
                tierT: 1.0f,
                ConiferHeight);
        }

        return mc.ToArrayMesh();
    }

    /// <summary>
    /// Builds an 8.5 m European birch/oak deciduous tree with curved forked trunk, 4 primary limbs,
    /// 4 secondary branches, and 22 intersecting cupped leafy spray cards (base Y = 0.0, crown top Y = 8.5).
    /// </summary>
    public static ArrayMesh BuildDeciduousMesh()
    {
        MeshCollector mc = new();

        Color barkRoot = new(0.60f, 0.58f, 0.56f, 0.0f);
        Color barkMid = new(0.90f, 0.88f, 0.86f, 0.0f);
        Color barkLimb = new(0.82f, 0.80f, 0.78f, 0.0f);

        // Curved trunk + 4 primary fork limbs + 4 secondary twigs (clearly visible as charred skeleton after shelling)
        Vector3 trunkMid = new(0.06f, 1.75f, -0.04f);
        Vector3 forkBase = new(0.10f, 3.15f, -0.06f);
        mc.AddTaperedLimb(new Vector3(0f, 0.0f, 0f), trunkMid, 0.44f, 0.34f, 6, barkRoot, barkMid, 0.0f);
        mc.AddTaperedLimb(trunkMid, forkBase, 0.34f, 0.27f, 6, barkMid, barkMid, 0.0f);

        Vector3 limbA = new(-1.62f, 5.55f, 1.05f);
        Vector3 limbB = new(1.68f, 5.35f, 0.75f);
        Vector3 limbC = new(0.12f, 6.25f, -1.58f);
        Vector3 limbD = new(-0.85f, 6.45f, -0.25f);
        mc.AddTaperedLimb(forkBase, limbA, 0.20f, 0.075f, 5, barkMid, barkLimb, 0.1f);
        mc.AddTaperedLimb(forkBase, limbB, 0.19f, 0.075f, 5, barkMid, barkLimb, 0.2f);
        mc.AddTaperedLimb(forkBase, limbC, 0.20f, 0.075f, 5, barkMid, barkLimb, 0.3f);
        mc.AddTaperedLimb(forkBase, limbD, 0.16f, 0.065f, 4, barkMid, barkLimb, 0.4f);

        // Secondary branches for realistic forked winter/burned silhouette
        mc.AddTaperedLimb(forkBase.Lerp(limbA, 0.55f), new Vector3(-2.35f, 5.20f, -0.25f), 0.10f, 0.035f, 4, barkLimb, barkLimb, 0.15f);
        mc.AddTaperedLimb(forkBase.Lerp(limbB, 0.58f), new Vector3(2.15f, 5.85f, -0.85f), 0.10f, 0.035f, 4, barkLimb, barkLimb, 0.25f);
        mc.AddTaperedLimb(forkBase.Lerp(limbC, 0.55f), new Vector3(0.95f, 6.90f, -1.90f), 0.09f, 0.030f, 4, barkLimb, barkLimb, 0.35f);
        mc.AddTaperedLimb(forkBase.Lerp(limbD, 0.60f), new Vector3(0.15f, 7.30f, 0.85f), 0.09f, 0.030f, 4, barkLimb, barkLimb, 0.45f);

        // 22 multi-angle intersecting leafy canopy cards clustered around the limbs (volumetric from 15 deg to 85 deg)
        Vector3 canopyCenter = new(0.0f, 5.5f, 0.0f);
        (Vector3 Center, float HalfSize, float YawDeg, float TiltDeg, float ClusterU, float TierT)[] cards =
        [
            // Top crown dome (peaks exactly at Y = 8.50 m)
            (new Vector3(0.05f, 7.25f, -0.05f), 1.95f, 15f, 38f, 0.08f, 1.00f),
            (new Vector3(-0.20f, 7.15f, 0.15f), 1.90f, 110f, 42f, 0.14f, 0.96f),
            (new Vector3(0.30f, 7.05f, -0.25f), 1.85f, 225f, 36f, 0.20f, 0.94f),
            (new Vector3(0.00f, 7.65f, 0.00f), 1.90f, 45f, 74f, 0.24f, 1.00f), // Nearly horizontal top umbrella

            // Upper-mid ring (full lush shoulders)
            (new Vector3(-1.85f, 5.85f, 1.15f), 1.95f, 32f, 46f, 0.30f, 0.72f),
            (new Vector3(-1.55f, 5.65f, 1.35f), 1.80f, 128f, 58f, 0.34f, 0.68f),
            (new Vector3(1.90f, 5.65f, 0.88f), 1.95f, 165f, 48f, 0.40f, 0.68f),
            (new Vector3(1.65f, 5.80f, 0.65f), 1.85f, 70f, 62f, 0.44f, 0.70f),
            (new Vector3(0.20f, 6.05f, -1.85f), 1.95f, 265f, 45f, 0.50f, 0.76f),
            (new Vector3(0.45f, 5.95f, -1.55f), 1.82f, 185f, 60f, 0.54f, 0.72f),
            (new Vector3(-1.60f, 6.10f, -1.10f), 1.85f, 315f, 48f, 0.60f, 0.74f),
            (new Vector3(1.55f, 6.00f, -1.15f), 1.82f, 218f, 50f, 0.64f, 0.72f),

            // Lower outer skirt (fills side view at low 20 deg pitch)
            (new Vector3(-2.15f, 4.75f, 0.05f), 1.78f, 12f, 32f, 0.70f, 0.48f),
            (new Vector3(2.10f, 4.65f, -0.15f), 1.75f, 192f, 34f, 0.74f, 0.46f),
            (new Vector3(-0.35f, 4.70f, 2.05f), 1.78f, 98f, 35f, 0.78f, 0.48f),
            (new Vector3(0.35f, 4.80f, -2.05f), 1.76f, 278f, 36f, 0.82f, 0.50f),
            (new Vector3(-1.45f, 4.60f, -1.45f), 1.72f, 325f, 42f, 0.86f, 0.44f),
            (new Vector3(1.45f, 4.55f, 1.40f), 1.70f, 142f, 44f, 0.90f, 0.44f),

            // Crossed inner core volume cards (eliminates hollow gaps from any orbit angle)
            (new Vector3(-0.40f, 5.80f, 0.35f), 1.85f, 20f, 18f, 0.92f, 0.64f),
            (new Vector3(0.45f, 5.75f, -0.35f), 1.85f, 110f, 20f, 0.94f, 0.62f),
            (new Vector3(0.05f, 5.25f, 0.05f), 1.95f, 60f, 78f, 0.96f, 0.56f),
            (new Vector3(-0.10f, 6.45f, -0.10f), 1.90f, 155f, 72f, 0.98f, 0.82f),
        ];

        for (int i = 0; i < cards.Length; i++)
        {
            var c = cards[i];
            float yaw = Mathf.DegToRad(c.YawDeg);
            float tilt = Mathf.DegToRad(c.TiltDeg);
            Basis rot = Basis.Identity.Rotated(Vector3.Up, yaw).Rotated(Vector3.Right, tilt);
            Vector3 axisU = rot.Column0.Normalized();
            Vector3 axisV = rot.Column1.Normalized();
            float aoCenter = 0.76f + c.TierT * 0.24f;
            float aoEdge = 0.86f + c.TierT * 0.22f;

            mc.AddLeafClusterCard(
                c.Center,
                axisU,
                axisV,
                c.HalfSize,
                c.HalfSize * 0.92f,
                cupDepth: 0.34f,
                canopyCenter,
                aoCenter,
                aoEdge,
                c.ClusterU,
                c.TierT,
                DeciduousHeight);
        }

        // Guarantee exact 8.50 m upper bound with a crowning leaf cluster tip
        mc.AddLeafClusterCard(
            new Vector3(0.0f, 7.62f, 0.0f),
            Vector3.Right,
            Vector3.Up,
            halfW: 1.15f,
            halfH: DeciduousHeight - 7.62f,
            cupDepth: 0.22f,
            canopyCenter,
            aoCenter: 1.02f,
            aoEdge: 1.08f,
            clusterU: 0.05f,
            tierT: 1.0f,
            DeciduousHeight);

        return mc.ToArrayMesh();
    }

    /// <summary>
    /// Builds a lightweight 30-triangle distant LOD1 conifer (4.8x fewer tris than LOD0) preserving exact
    /// 13.0 m silhouette, bark/foliage vertex alpha split, and UV2 defoliation seeds for ForestDestructionController.
    /// </summary>
    public static ArrayMesh BuildConiferLod1Mesh()
    {
        MeshCollector mc = new();
        Color barkRoot = new(0.62f, 0.58f, 0.55f, 0.0f);
        Color barkTop = new(0.82f, 0.80f, 0.78f, 0.0f);

        // Single 4-sided tapered trunk (8 tris)
        mc.AddTaperedLimb(new Vector3(0f, 0.0f, 0f), new Vector3(0f, 11.8f, 0f), 0.50f, 0.08f, 4, barkRoot, barkTop, 0.0f);

        Vector3 canopyCenter = new(0f, 5.4f, 0f);
        (float BaseY, int Count, float Length, float HalfW, float Droop, float PitchUp, float YawOff, float TierT)[] whorls =
        [
            (2.80f, 3, 5.05f, 3.30f, 1.25f, -0.02f, 0.15f, 0.14f),
            (5.55f, 3, 4.15f, 2.85f, 0.95f, 0.05f, 1.20f, 0.48f),
            (8.25f, 3, 2.85f, 2.15f, 0.55f, 0.16f, 2.25f, 0.78f),
        ];

        int cardSeq = 0;
        for (int w = 0; w < whorls.Length; w++)
        {
            var wh = whorls[w];
            float aoInner = 0.84f + wh.TierT * 0.10f;
            float aoOuter = 1.04f + wh.TierT * 0.06f;
            for (int i = 0; i < wh.Count; i++)
            {
                float yaw = wh.YawOff + i * (MathF.Tau / wh.Count);
                Vector3 horiz = new(MathF.Cos(yaw), 0f, MathF.Sin(yaw));
                Vector3 side = new(-MathF.Sin(yaw), 0f, MathF.Cos(yaw));
                Vector3 outDir = (horiz + Vector3.Up * wh.PitchUp).Normalized();
                float clusterU = ((cardSeq++ * 7) % 11) / 11.0f;
                mc.AddCurvedBoughCard(
                    horiz * 0.10f + Vector3.Up * wh.BaseY,
                    outDir,
                    side,
                    wh.Length,
                    wh.HalfW,
                    wh.Droop,
                    vFoldLift: 0.36f,
                    canopyCenter,
                    aoInner,
                    aoOuter,
                    clusterU,
                    wh.TierT,
                    ConiferHeight);
            }
        }

        // 2 crossed apex cards reaching Y = 13.0 m
        for (int s = 0; s < 2; s++)
        {
            float yaw = s * (MathF.PI * 0.5f) + 0.35f;
            Vector3 horiz = new(MathF.Cos(yaw), 0f, MathF.Sin(yaw));
            Vector3 side = new(-MathF.Sin(yaw), 0f, MathF.Cos(yaw));
            Vector3 outDir = (horiz * 0.32f + Vector3.Up * 0.95f).Normalized();
            mc.AddCurvedBoughCard(
                new Vector3(0f, 10.25f, 0f),
                outDir,
                side,
                length: (ConiferHeight - 10.25f) / 0.95f,
                halfWidth: 1.35f,
                droop: 0.04f,
                vFoldLift: 0.10f,
                canopyCenter,
                aoInner: 0.68f,
                aoOuter: 0.74f,
                clusterU: 0.90f,
                tierT: 1.0f,
                ConiferHeight);
        }

        return mc.ToArrayMesh();
    }

    /// <summary>
    /// Builds a lightweight 24-triangle distant LOD1 deciduous tree (5.8x fewer tris than LOD0) preserving
    /// 8.5 m silhouette, bark/foliage vertex alpha split, and UV2 defoliation seeds.
    /// </summary>
    public static ArrayMesh BuildDeciduousLod1Mesh()
    {
        MeshCollector mc = new();
        Color barkRoot = new(0.60f, 0.58f, 0.56f, 0.0f);
        Color barkTop = new(0.86f, 0.84f, 0.82f, 0.0f);

        // Single 4-sided tapered trunk (8 tris)
        mc.AddTaperedLimb(new Vector3(0f, 0.0f, 0f), new Vector3(0.06f, 4.6f, -0.04f), 0.44f, 0.16f, 4, barkRoot, barkTop, 0.0f);

        Vector3 canopyCenter = new(0.0f, 5.5f, 0.0f);
        (Vector3 Center, float HalfSize, float YawDeg, float TiltDeg, float ClusterU, float TierT)[] cards =
        [
            (new Vector3(0.00f, 7.45f, 0.00f), 2.55f, 35f, 72f, 0.10f, 1.00f),
            (new Vector3(-1.45f, 5.85f, 1.05f), 2.55f, 32f, 44f, 0.24f, 0.72f),
            (new Vector3(1.55f, 5.75f, 0.85f), 2.55f, 152f, 46f, 0.38f, 0.70f),
            (new Vector3(0.15f, 5.95f, -1.55f), 2.55f, 268f, 44f, 0.52f, 0.74f),
            (new Vector3(-1.35f, 5.65f, -1.10f), 2.45f, 315f, 48f, 0.66f, 0.68f),
            (new Vector3(0.05f, 5.35f, 0.05f), 2.60f, 18f, 20f, 0.78f, 0.58f),
            (new Vector3(-0.05f, 5.45f, -0.05f), 2.60f, 108f, 22f, 0.88f, 0.60f),
            (new Vector3(0.00f, 6.25f, 0.00f), 2.45f, 65f, 78f, 0.96f, 0.84f),
        ];

        for (int i = 0; i < cards.Length; i++)
        {
            var c = cards[i];
            Basis rot = Basis.Identity.Rotated(Vector3.Up, Mathf.DegToRad(c.YawDeg)).Rotated(Vector3.Right, Mathf.DegToRad(c.TiltDeg));
            float aoCenter = 0.78f + c.TierT * 0.22f;
            float aoEdge = 0.88f + c.TierT * 0.20f;
            mc.AddLeafClusterCard(
                c.Center,
                rot.Column0.Normalized(),
                rot.Column1.Normalized(),
                c.HalfSize,
                c.HalfSize * 0.92f,
                cupDepth: 0.30f,
                canopyCenter,
                aoCenter,
                aoEdge,
                c.ClusterU,
                c.TierT,
                DeciduousHeight);
        }

        return mc.ToArrayMesh();
    }

    /// <summary>
    /// Builds a jagged splintered tree stump (0..1.85 m) placed at the root base of felled trunks.
    /// </summary>
    public static ArrayMesh BuildSplinteredStumpMesh()
    {
        MeshCollector mc = new();
        Color barkRoot = new(0.45f, 0.43f, 0.41f, 0.0f);
        Color barkTop = new(0.88f, 0.80f, 0.68f, 0.0f);

        // Main flared root base
        mc.AddTaperedLimb(new Vector3(0f, -0.10f, 0f), new Vector3(0.03f, 1.15f, -0.02f), 0.56f, 0.34f, 6, barkRoot, barkTop, 0.0f);
        // 3 jagged splintered wood shards sticking up from the snapped fracture
        mc.AddTaperedLimb(new Vector3(0.10f, 0.95f, 0.08f), new Vector3(0.20f, 1.85f, 0.14f), 0.14f, 0.025f, 4, barkTop, barkTop, 0.0f);
        mc.AddTaperedLimb(new Vector3(-0.14f, 0.92f, 0.06f), new Vector3(-0.24f, 1.58f, 0.12f), 0.13f, 0.025f, 4, barkTop, barkTop, 0.0f);
        mc.AddTaperedLimb(new Vector3(0.02f, 0.90f, -0.14f), new Vector3(0.05f, 1.42f, -0.22f), 0.12f, 0.025f, 4, barkTop, barkTop, 0.0f);

        return mc.ToArrayMesh();
    }

    /// <summary>
    /// Builds an ultra-lightweight 8-triangle woodland understory bush/fern cluster (0..2.2 m)
    /// to ground tree trunks into the forest floor with minimal GPU overhead.
    /// </summary>
    public static ArrayMesh BuildUnderstoryBushMesh()
    {
        MeshCollector mc = new();
        Vector3 center = new(0f, 1.0f, 0f);
        (Vector3 Pos, float HalfW, float HalfH, float YawDeg, float TiltDeg, float ClusterU)[] cards =
        [
            (new Vector3(0.0f, 1.05f, 0.0f), 1.95f, 1.15f, 15f, 22f, 0.18f),
            (new Vector3(0.15f, 1.00f, -0.10f), 1.85f, 1.10f, 75f, 25f, 0.44f),
            (new Vector3(-0.12f, 0.95f, 0.12f), 1.90f, 1.08f, 138f, 20f, 0.72f),
            (new Vector3(0.02f, 1.35f, 0.02f), 1.85f, 1.75f, 45f, 76f, 0.90f), // Top leafy cap
        ];

        for (int i = 0; i < cards.Length; i++)
        {
            var c = cards[i];
            Basis rot = Basis.Identity.Rotated(Vector3.Up, Mathf.DegToRad(c.YawDeg)).Rotated(Vector3.Right, Mathf.DegToRad(c.TiltDeg));
            mc.AddLeafClusterCard(
                c.Pos,
                rot.Column0.Normalized(),
                rot.Column1.Normalized(),
                c.HalfW,
                c.HalfH,
                cupDepth: 0.25f,
                center,
                aoCenter: 0.62f,
                aoEdge: 0.86f,
                c.ClusterU,
                tierT: 0.25f,
                maxY: 2.35f);
        }

        return mc.ToArrayMesh();
    }
}
