using DeadGround.Engine;
using DeadGround.Engine.Net;
using DeadGround.Rules.Ops;
using Godot;

namespace DeadGround.Client;

/// <summary>
/// Pure presentation controller for interactive woodland battle damage:
/// blast defoliation, mid-height snapped charred matchsticks, splintered root stumps,
/// terrain-conformed scorched-earth ash decals, billowing dark battle smoke,
/// flickering flame tongues/sparks, fluttering branch debris, and gravity-driven tree felling
/// from explosions or vehicle contact.
/// Zero gameplay dependencies and zero steady-state heap allocations.
/// </summary>
internal sealed class ForestDestructionController
{
    internal const int MaxActiveTrees = 1024;
    private const int MaxSmokePlumes = 32;
    private const int PuffsPerPlume = 6;
    private const int SparksPerPlume = 4;
    private const int MaxLeafBursts = 20;
    private const int LeavesPerBurst = 14;
    private const int MaxScorchDecals = 24;
    private const int MaxStumps = 96;

    private struct TreeRecord
    {
        public float X;
        public float Y;
        public float Z;
        public float BaseScale;
        public float BaseYaw;
        public float BaseLeanX;
        public float BaseLeanZ;
        public float HueVar;
        public float CharAmount;
        public float BurnTimer;
        public float BurnDuration;
        public float FoliageHealth;
        public float FallAngle;
        public float FallTargetAngle;
        public float FallAngularVel;
        public float FallDirX;
        public float FallDirZ;
        public int MultiMeshIndex;
        public int InstanceIndex;
        public byte Kind; // 0 = deciduous, 1 = conifer, 2 = understory bush
        public bool IsSnapped;
        public bool HasStump;
        public bool IsActive;
    }

    private struct SmokePlume
    {
        public Vector3 BasePos;
        public float Age;
        public float Lifetime;
        public float Scale;
        public float Seed;
        public bool Active;
    }

    private struct LeafBurst
    {
        public Vector3 Origin;
        public Vector3 VelocityBias;
        public float Age;
        public float Duration;
        public float Seed;
        public bool Scorched;
        public bool Active;
    }

    private struct ScorchDecal
    {
        public float Heat;
        public float Strength;
        public bool Active;
    }

    private readonly float _chunkSize;
    private readonly int _chunkCols;
    private readonly int _chunkRows;
    private readonly List<MultiMesh> _coniferMeshes = [];
    private readonly List<MultiMesh> _deciduousMeshes = [];
    private readonly List<MultiMesh> _understoryMeshes = [];
    private TreeRecord[] _trees = [];
    private int[] _chunkStart = [];
    private int[] _chunkCount = [];
    private readonly int[] _activeTreeIndices = new int[MaxActiveTrees];
    private int _activeTreeCount;

    private readonly SmokePlume[] _plumes = new SmokePlume[MaxSmokePlumes];
    private int _nextPlumeCursor;
    private readonly LeafBurst[] _bursts = new LeafBurst[MaxLeafBursts];
    private int _nextBurstCursor;
    private readonly ScorchDecal[] _scorches = new ScorchDecal[MaxScorchDecals];
    private int _nextScorchCursor;
    private int _activeScorchCount;
    private int _nextStumpCursor;
    private int _activeStumpCount;

    private Func<float, float, float>? _sampleHeight;
    private MultiMeshInstance3D? _smokeMultiMeshInstance;
    private MultiMesh? _smokeMultiMesh;
    private MultiMeshInstance3D? _sparkMultiMeshInstance;
    private MultiMesh? _sparkMultiMesh;
    private MultiMeshInstance3D? _leafMultiMeshInstance;
    private MultiMesh? _leafMultiMesh;
    private readonly Decal?[] _scorchDecals = new Decal?[MaxScorchDecals];
    private MultiMeshInstance3D? _stumpMultiMeshInstance;
    private MultiMesh? _stumpMultiMesh;
    private ShaderMaterial? _stumpMaterial;
    private uint _lastProcessedEventId;
    private int _damagedTreeCount;
    private int _fallenTreeCount;

    public int TotalTrackedTrees => _trees.Length;
    public int DamagedTreeCount => _damagedTreeCount;
    public int FallenTreeCount => _fallenTreeCount;
    public int ActiveAnimatedTreeCount => _activeTreeCount;

    public ForestDestructionController(float chunkSize, int chunkCols, int chunkRows)
    {
        _chunkSize = chunkSize;
        _chunkCols = chunkCols;
        _chunkRows = chunkRows;
    }

    public bool TryGetTreeState(
        int treeIndex,
        out Vector3 worldPos,
        out float charAmount,
        out float burnGlow,
        out float foliageHealth,
        out float fallAngle)
    {
        if (treeIndex < 0 || treeIndex >= _trees.Length)
        {
            worldPos = default;
            charAmount = 0f;
            burnGlow = 0f;
            foliageHealth = 1f;
            fallAngle = 0f;
            return false;
        }
        ref readonly TreeRecord tree = ref _trees[treeIndex];
        worldPos = new Vector3(tree.X, tree.Y, tree.Z);
        charAmount = tree.CharAmount;
        burnGlow = tree.BurnDuration > 0.1f ? Math.Clamp(tree.BurnTimer / tree.BurnDuration, 0f, 1f) : 0f;
        foliageHealth = tree.FoliageHealth;
        fallAngle = tree.FallAngle;
        return true;
    }

    public void Initialize(
        Node3D parent,
        IReadOnlyList<(MultiMesh MultiMesh, List<Transform3D> Transforms)> coniferChunks,
        IReadOnlyList<(MultiMesh MultiMesh, List<Transform3D> Transforms)> deciduousChunks,
        Func<float, float, float> hueHash,
        Func<float, float, float>? sampleHeight = null,
        IReadOnlyList<(MultiMesh MultiMesh, List<Transform3D> Transforms)>? understoryChunks = null)
    {
        _coniferMeshes.Clear();
        _deciduousMeshes.Clear();
        _understoryMeshes.Clear();
        _activeTreeCount = 0;
        _damagedTreeCount = 0;
        _fallenTreeCount = 0;
        _lastProcessedEventId = 0;
        _sampleHeight = sampleHeight;

        int totalChunks = _chunkCols * _chunkRows;
        List<TreeRecord>[] chunkBuckets = new List<TreeRecord>[totalChunks];
        for (int i = 0; i < totalChunks; i++) chunkBuckets[i] = [];

        int totalCount = 0;
        for (int m = 0; m < coniferChunks.Count; m++)
        {
            MultiMesh mm = coniferChunks[m].MultiMesh;
            List<Transform3D> transforms = coniferChunks[m].Transforms;
            int meshIdx = _coniferMeshes.Count;
            _coniferMeshes.Add(mm);
            CollectFromChunk(mm, transforms, meshIdx, kind: 1, hueHash, chunkBuckets, ref totalCount);
        }

        for (int m = 0; m < deciduousChunks.Count; m++)
        {
            MultiMesh mm = deciduousChunks[m].MultiMesh;
            List<Transform3D> transforms = deciduousChunks[m].Transforms;
            int meshIdx = _deciduousMeshes.Count;
            _deciduousMeshes.Add(mm);
            CollectFromChunk(mm, transforms, meshIdx, kind: 0, hueHash, chunkBuckets, ref totalCount);
        }

        if (understoryChunks is not null)
        {
            for (int m = 0; m < understoryChunks.Count; m++)
            {
                MultiMesh mm = understoryChunks[m].MultiMesh;
                List<Transform3D> transforms = understoryChunks[m].Transforms;
                int meshIdx = _understoryMeshes.Count;
                _understoryMeshes.Add(mm);
                CollectFromChunk(mm, transforms, meshIdx, kind: 2, hueHash, chunkBuckets, ref totalCount);
            }
        }

        _trees = new TreeRecord[totalCount];
        _chunkStart = new int[totalChunks];
        _chunkCount = new int[totalChunks];
        int writeCursor = 0;
        for (int c = 0; c < totalChunks; c++)
        {
            _chunkStart[c] = writeCursor;
            List<TreeRecord> list = chunkBuckets[c];
            _chunkCount[c] = list.Count;
            for (int i = 0; i < list.Count; i++)
            {
                _trees[writeCursor++] = list[i];
            }
        }

        SetupPooledVfx(parent);
    }

    public void SyncFogParameters(ImageTexture? fogTex, Vector2 mapSize, bool fogEnabled)
    {
        ApplyFog(_stumpMaterial, fogTex, mapSize, fogEnabled);
    }

    public void SetFogEnabled(bool enabled)
    {
        _stumpMaterial?.SetShaderParameter("fog_enabled", enabled);
    }

    public void SetWetness(float wetness)
    {
        float w = Math.Clamp(wetness, 0f, 1f);
        _stumpMaterial?.SetShaderParameter("wetness", w);
    }

    private static void ApplyFog(ShaderMaterial? mat, ImageTexture? fogTex, Vector2 mapSize, bool fogEnabled)
    {
        if (mat is null) return;
        mat.SetShaderParameter("map_size", mapSize);
        if (fogTex is not null)
        {
            mat.SetShaderParameter("fog_texture", fogTex);
            mat.SetShaderParameter("fog_enabled", fogEnabled);
        }
        else
        {
            mat.SetShaderParameter("fog_enabled", false);
        }
    }

    private void CollectFromChunk(
        MultiMesh mm,
        List<Transform3D> transforms,
        int meshIdx,
        byte kind,
        Func<float, float, float> hueHash,
        List<TreeRecord>[] chunkBuckets,
        ref int totalCount)
    {
        int count = transforms.Count;
        for (int i = 0; i < count; i++)
        {
            Transform3D tr = transforms[i];
            Vector3 p = tr.Origin;
            float scale = tr.Basis.Scale.X;
            Vector3 euler = tr.Basis.Orthonormalized().GetEuler();
            float hueVar = Math.Clamp(hueHash(p.X, p.Z), 0.02f, 0.98f);

            // Custom data layout: R=hue_var (negative = snapped matchstick), G=char_amount, B=burn_glow, A=foliage_health
            mm.SetInstanceCustomData(i, new Color(hueVar, 0f, 0f, 1f));

            int cx = Math.Clamp((int)(p.X / _chunkSize), 0, _chunkCols - 1);
            int cz = Math.Clamp((int)(p.Z / _chunkSize), 0, _chunkRows - 1);
            chunkBuckets[cz * _chunkCols + cx].Add(new TreeRecord
            {
                X = p.X,
                Y = p.Y,
                Z = p.Z,
                BaseScale = scale > 0.05f ? scale : 1f,
                BaseYaw = euler.Y,
                BaseLeanX = euler.X,
                BaseLeanZ = euler.Z,
                HueVar = hueVar,
                FoliageHealth = 1f,
                MultiMeshIndex = meshIdx,
                InstanceIndex = i,
                Kind = kind
            });
            totalCount++;
        }
    }

    private void SetupPooledVfx(Node3D parent)
    {
        Texture2D? smokeTex = GD.Load<Texture2D>("res://Assets/Foliage/battle_smoke_puff.png") ?? CreateSoftPuffTexture();
        Texture2D? scorchTex = GD.Load<Texture2D>("res://Assets/Foliage/scorch_ash_albedo.png");
        Texture2D? scorchEmissiveTex = GD.Load<Texture2D>("res://Assets/Foliage/scorch_coals_emission.png");
        Texture2D? leafTex = GD.Load<Texture2D>("res://Assets/Foliage/deciduous_branch_albedo.png");
        Texture2D? macroTex = GD.Load<Texture2D>("res://Assets/Terrain/macro_noise.png");

        // 1. Preallocated pooled Forward+ Decals so blast scorch craters conform seamlessly to sloped/curved hills
        Node3D scorchRoot = new() { Name = "ForestScorchDecalPool" };
        parent.AddChild(scorchRoot);
        for (int i = 0; i < MaxScorchDecals; i++)
        {
            Decal decal = new()
            {
                Name = $"ScorchDecal_{i}",
                TextureAlbedo = scorchTex,
                TextureEmission = scorchEmissiveTex,
                EmissionEnergy = 0f,
                AlbedoMix = 0.92f,
                NormalFade = 0.62f,
                UpperFade = 0.35f,
                LowerFade = 0.35f,
                DistanceFadeEnabled = true,
                DistanceFadeBegin = 900f,
                DistanceFadeLength = 300f,
                Visible = false
            };
            scorchRoot.AddChild(decal);
            _scorchDecals[i] = decal;
        }

        // 2. Jagged charred splintered stumps left behind at root bases of felled trees
        Shader? treeShader = GD.Load<Shader>("res://UstyeTree.gdshader");
        _stumpMaterial = new ShaderMaterial { Shader = treeShader };
        if (macroTex is not null) _stumpMaterial.SetShaderParameter("macro_tex", macroTex);
        _stumpMaterial.SetShaderParameter("bark_tint", new Color("3c2f23"));
        _stumpMultiMesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseCustomData = true,
            Mesh = TreeMeshBuilder.BuildSplinteredStumpMesh(),
            InstanceCount = MaxStumps,
            VisibleInstanceCount = 0
        };
        _stumpMultiMeshInstance = new MultiMeshInstance3D
        {
            Name = "ForestSplinteredStumpPool",
            Multimesh = _stumpMultiMesh,
            MaterialOverride = _stumpMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        parent.AddChild(_stumpMultiMeshInstance);

        // 3. Thick billowing dark charcoal/soot battle smoke plumes
        QuadMesh smokeQuad = new() { Size = new Vector2(5.4f, 5.4f) };
        StandardMaterial3D smokeMat = new()
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
            BillboardKeepScale = true,
            VertexColorUseAsAlbedo = true,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            NoDepthTest = false,
            RenderPriority = 12,
            AlbedoTexture = smokeTex
        };
        _smokeMultiMesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            Mesh = smokeQuad,
            InstanceCount = MaxSmokePlumes * PuffsPerPlume,
            VisibleInstanceCount = 0
        };
        _smokeMultiMeshInstance = new MultiMeshInstance3D
        {
            Name = "ForestFireSmokePool",
            Multimesh = _smokeMultiMesh,
            MaterialOverride = smokeMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        parent.AddChild(_smokeMultiMeshInstance);

        // 4. Additive flickering ground-hugging flame tongues & rising glowing embers/sparks
        QuadMesh sparkQuad = new() { Size = new Vector2(1.35f, 1.30f) };
        StandardMaterial3D sparkMat = new()
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
            BillboardKeepScale = true,
            VertexColorUseAsAlbedo = true,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            NoDepthTest = false,
            RenderPriority = 13,
            AlbedoTexture = smokeTex
        };
        _sparkMultiMesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            Mesh = sparkQuad,
            InstanceCount = MaxSmokePlumes * SparksPerPlume,
            VisibleInstanceCount = 0
        };
        _sparkMultiMeshInstance = new MultiMeshInstance3D
        {
            Name = "ForestFlameSparkPool",
            Multimesh = _sparkMultiMesh,
            MaterialOverride = sparkMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        parent.AddChild(_sparkMultiMeshInstance);

        // 5. Fluttering blown-off foliage/branch splinter burst pool
        QuadMesh leafQuad = new() { Size = new Vector2(1.45f, 1.25f) };
        StandardMaterial3D leafMat = new()
        {
            Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor,
            AlphaScissorThreshold = 0.35f,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            VertexColorUseAsAlbedo = true,
            RenderPriority = 11,
            AlbedoTexture = leafTex
        };
        _leafMultiMesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            Mesh = leafQuad,
            InstanceCount = MaxLeafBursts * LeavesPerBurst,
            VisibleInstanceCount = 0
        };
        _leafMultiMeshInstance = new MultiMeshInstance3D
        {
            Name = "ForestFoliageBurstPool",
            Multimesh = _leafMultiMesh,
            MaterialOverride = leafMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        parent.AddChild(_leafMultiMeshInstance);
    }

    private static ImageTexture CreateSoftPuffTexture()
    {
        const int sz = 64;
        byte[] pixels = new byte[sz * sz * 4];
        float half = sz * 0.5f;
        for (int y = 0; y < sz; y++)
        {
            for (int x = 0; x < sz; x++)
            {
                float dx = (x + 0.5f - half) / half;
                float dy = (y + 0.5f - half) / half;
                float d = MathF.Sqrt(dx * dx + dy * dy);
                float a = Math.Clamp(1f - d, 0f, 1f);
                a = a * a * (3f - 2f * a);
                int idx = (y * sz + x) * 4;
                pixels[idx] = 255;
                pixels[idx + 1] = 255;
                pixels[idx + 2] = 255;
                pixels[idx + 3] = (byte)(a * 255f);
            }
        }
        Image img = Image.CreateFromData(sz, sz, false, Image.Format.Rgba8, pixels);
        return ImageTexture.CreateFromImage(img);
    }

    private static bool IsInfantryOrAirborne(ushort definition, UnitCatalog? catalog, out bool found)
    {
        UnitCatalog activeCatalog = catalog ?? UnitViewSet.GetDefaultCatalog();
        if (definition < activeCatalog.Units.Length)
        {
            found = true;
            UnitDefinition def = activeCatalog.Units[definition];
            bool isInfantry =
                string.Equals(def.Classification, "infantry", StringComparison.OrdinalIgnoreCase) ||
                (def.Capabilities & TraversabilityCapabilities.DenseForest) != 0;
            bool isAirborne =
                def.Flight is not null ||
                string.Equals(def.Classification, "helicopter", StringComparison.OrdinalIgnoreCase);
            return isInfantry || isAirborne;
        }
        found = false;
        return true;
    }

    private static bool IsInfantryDefinition(ushort definition, UnitCatalog? catalog, out bool found)
    {
        UnitCatalog activeCatalog = catalog ?? UnitViewSet.GetDefaultCatalog();
        if (definition < activeCatalog.Units.Length)
        {
            found = true;
            UnitDefinition def = activeCatalog.Units[definition];
            return string.Equals(def.Classification, "infantry", StringComparison.OrdinalIgnoreCase) ||
                   (def.Capabilities & TraversabilityCapabilities.DenseForest) != 0;
        }
        found = false;
        return true;
    }

    public void ProcessCombatEvents(ReadOnlySpan<CombatEventObservation> events, UnitCatalog? catalog = null)
    {
        if (_trees.Length == 0 || events.Length == 0) return;

        for (int i = 0; i < events.Length; i++)
        {
            CombatEventObservation ev = events[i];
            if (ev.EventId <= _lastProcessedEventId) continue;
            _lastProcessedEventId = ev.EventId;

            switch (ev.Kind)
            {
                case CombatEventKind.ArtilleryImpact:
                    ApplyExplosion(new Vector3(ev.Target.X, ev.Target.Y, ev.Target.Z), radius: 28f, intensity: 1.0f);
                    break;
                case CombatEventKind.UnitDestroyed:
                    // Only explosive vehicle/aircraft destructions blast nearby trees; infantry deaths never burn forests
                    if (!IsInfantryDefinition(ev.PresentationId, catalog, out bool victimFound) && victimFound)
                    {
                        ApplyExplosion(new Vector3(ev.Target.X, ev.Target.Y, ev.Target.Z), radius: 18f, intensity: 0.85f);
                    }
                    break;
                case CombatEventKind.MissileDetonated:
                    ApplyExplosion(new Vector3(ev.Target.X, ev.Target.Y, ev.Target.Z), radius: 22f, intensity: 0.90f);
                    break;
                case CombatEventKind.StructureCollapsed:
                case CombatEventKind.StructureFloorCollapsed:
                    ApplyExplosion(new Vector3(ev.Target.X, ev.Target.Y, ev.Target.Z), radius: 20f, intensity: 0.75f);
                    break;
                case CombatEventKind.ShotFired:
                    // Weapon kind is encoded in the upper byte of PresentationId; ignore rifles and machine guns
                    WeaponPresentationKind weaponKind = WeaponPresentation.GetKind(ev.PresentationId);
                    if (weaponKind == WeaponPresentationKind.Cannon)
                    {
                        ApplyExplosion(new Vector3(ev.Target.X, ev.Target.Y, ev.Target.Z), radius: 11f, intensity: 0.55f);
                    }
                    else if (weaponKind == WeaponPresentationKind.AntiTankRocket)
                    {
                        ApplyExplosion(new Vector3(ev.Target.X, ev.Target.Y, ev.Target.Z), radius: 10f, intensity: 0.60f);
                    }
                    break;
            }
        }
    }

    public void ProcessVehicleContacts(ReadOnlySpan<OwnUnitObservation> ownUnits, UnitCatalog? catalog = null)
    {
        if (_trees.Length == 0 || ownUnits.Length == 0) return;

        for (int u = 0; u < ownUnits.Length; u++)
        {
            OwnUnitObservation unit = ownUnits[u];
            // Skip airborne helicopters, contained passengers, garrisoned infantry, and foot/airborne unit definitions
            if (unit.Altitude > 1.5f || unit.ContainerId != default || unit.GarrisonStructureId != default) continue;
            if (IsInfantryOrAirborne(unit.Definition, catalog, out bool unitFound) || !unitFound) continue;

            float ux = unit.Position.X;
            float uz = unit.Position.Y;
            const float crushRadius = 3.0f;
            float crushRadiusSq = crushRadius * crushRadius;
            float fwdX = MathF.Cos(unit.HullHeading);
            float fwdZ = MathF.Sin(unit.HullHeading);

            int minCx = Math.Clamp((int)((ux - crushRadius) / _chunkSize), 0, _chunkCols - 1);
            int maxCx = Math.Clamp((int)((ux + crushRadius) / _chunkSize), 0, _chunkCols - 1);
            int minCz = Math.Clamp((int)((uz - crushRadius) / _chunkSize), 0, _chunkRows - 1);
            int maxCz = Math.Clamp((int)((uz + crushRadius) / _chunkSize), 0, _chunkRows - 1);

            for (int cz = minCz; cz <= maxCz; cz++)
            {
                for (int cx = minCx; cx <= maxCx; cx++)
                {
                    int chunkId = cz * _chunkCols + cx;
                    int start = _chunkStart[chunkId];
                    int end = start + _chunkCount[chunkId];
                    for (int t = start; t < end; t++)
                    {
                        ref TreeRecord tree = ref _trees[t];
                        if (tree.FallTargetAngle > 0.8f) continue;
                        float dx = tree.X - ux;
                        float dz = tree.Z - uz;
                        float dSq = dx * dx + dz * dz;
                        if (dSq > crushRadiusSq) continue;

                        // Understory bushes flatten & scatter without leaving tree stumps
                        if (tree.Kind == 2)
                        {
                            tree.FoliageHealth = MathF.Min(tree.FoliageHealth, 0.15f);
                            WriteTreeCustomData(in tree);
                            continue;
                        }

                        float pushX = dx * 0.45f + fwdX;
                        float pushZ = dz * 0.45f + fwdZ;
                        float pushLen = MathF.Sqrt(pushX * pushX + pushZ * pushZ);
                        if (pushLen < 1e-4f)
                        {
                            pushX = 1f;
                            pushZ = 0f;
                        }
                        else
                        {
                            pushX /= pushLen;
                            pushZ /= pushLen;
                        }

                        bool wasUndamaged = tree.CharAmount < 0.01f && tree.FoliageHealth > 0.99f && tree.FallTargetAngle < 0.01f;
                        tree.FallDirX = pushX;
                        tree.FallDirZ = pushZ;
                        tree.FallTargetAngle = 1.48f;
                        tree.FallAngularVel = MathF.Max(tree.FallAngularVel, 1.8f);
                        tree.FoliageHealth = MathF.Min(tree.FoliageHealth, 0.52f);
                        if (wasUndamaged) _damagedTreeCount++;
                        _fallenTreeCount++;

                        if (!tree.HasStump)
                        {
                            tree.HasStump = true;
                            SpawnSplinteredStump(in tree, charAmt: 0.15f, burnGlow: 0f);
                        }

                        WriteTreeCustomData(in tree);
                        ActivateOrSettleTree(t);
                        SpawnLeafBurst(new Vector3(tree.X, tree.Y + 4.0f, tree.Z), new Vector3(pushX * 2.5f, 2.2f, pushZ * 2.5f), scorched: false, tree.HueVar);
                    }
                }
            }
        }
    }

    public int ApplyExplosion(Vector3 worldPos, float radius, float intensity)
    {
        if (_trees.Length == 0 || radius <= 0.1f || intensity <= 0.01f) return 0;

        float bx = worldPos.X;
        float by = worldPos.Y;
        float bz = worldPos.Z;
        float rSq = radius * radius;
        int minCx = Math.Clamp((int)((bx - radius) / _chunkSize), 0, _chunkCols - 1);
        int maxCx = Math.Clamp((int)((bx + radius) / _chunkSize), 0, _chunkCols - 1);
        int minCz = Math.Clamp((int)((bz - radius) / _chunkSize), 0, _chunkRows - 1);
        int maxCz = Math.Clamp((int)((bz + radius) / _chunkSize), 0, _chunkRows - 1);

        int affected = 0;
        int plumesSpawned = 0;
        int burstsSpawned = 0;

        for (int cz = minCz; cz <= maxCz; cz++)
        {
            for (int cx = minCx; cx <= maxCx; cx++)
            {
                int chunkId = cz * _chunkCols + cx;
                int start = _chunkStart[chunkId];
                int end = start + _chunkCount[chunkId];

                for (int t = start; t < end; t++)
                {
                    ref TreeRecord tree = ref _trees[t];
                    float dx = tree.X - bx;
                    float dz = tree.Z - bz;
                    float horizSq = dx * dx + dz * dz;
                    if (horizSq > rSq) continue;

                    // Account for 3D vertical clearance so high-altitude airbursts (e.g. SAM detonations) do not fell trees below
                    float treeHeight = (tree.Kind switch
                    {
                        1 => TreeMeshBuilder.ConiferHeight,
                        2 => 2.35f,
                        _ => TreeMeshBuilder.DeciduousHeight
                    }) * tree.BaseScale;
                    float clampedY = Math.Clamp(by, tree.Y, tree.Y + treeHeight);
                    float dy = by - clampedY;
                    float dSq = horizSq + dy * dy;
                    if (dSq > rSq) continue;

                    float dist = MathF.Sqrt(dSq);
                    float horizDist = MathF.Sqrt(horizSq);
                    float normDist = dist / radius;
                    float falloff = Math.Clamp((1f - normDist) * intensity, 0f, 1f);
                    if (falloff < 0.04f) continue;

                    bool wasUndamaged = tree.CharAmount < 0.01f && tree.FoliageHealth > 0.99f && tree.FallTargetAngle < 0.01f;
                    bool wasFallen = tree.FallTargetAngle > 0.8f;

                    float h = Hash01(tree.X * 0.17f + bx * 0.03f, tree.Z * 0.19f - bz * 0.05f);
                    float dirX = horizDist > 0.05f ? dx / horizDist : MathF.Cos(tree.BaseYaw);
                    float dirZ = horizDist > 0.05f ? dz / horizDist : MathF.Sin(tree.BaseYaw);

                    // Understory bushes scorch and evaporate cleanly inside blast zones without spawning tree stumps/plumes
                    if (tree.Kind == 2)
                    {
                        float bushStrip = normDist < 0.55f ? 1.0f : (0.55f + 0.45f * falloff);
                        tree.FoliageHealth = MathF.Max(0f, tree.FoliageHealth - bushStrip);
                        tree.CharAmount = Math.Clamp(tree.CharAmount + 0.65f * falloff + 0.25f, 0f, 1f);
                        WriteTreeCustomData(in tree);
                        continue;
                    }

                    if (normDist < 0.48f)
                    {
                        // Blast core: fells trunk outward, strips foliage, heavy charring, leaves charred stump + fire
                        tree.FallDirX = dirX;
                        tree.FallDirZ = dirZ;
                        tree.FallTargetAngle = MathF.Max(tree.FallTargetAngle, 1.44f + h * 0.12f);
                        tree.FallAngularVel = MathF.Max(tree.FallAngularVel, 1.7f + falloff * 2.1f);
                        tree.FoliageHealth = MathF.Min(tree.FoliageHealth, Math.Clamp(0.14f * h, 0f, 0.22f));
                        tree.CharAmount = MathF.Max(tree.CharAmount, Math.Clamp(0.80f + 0.20f * h, 0f, 1f));
                        if (intensity >= 0.65f)
                        {
                            float dur = 18f + h * 12f;
                            tree.BurnDuration = MathF.Max(tree.BurnDuration, dur);
                            tree.BurnTimer = MathF.Max(tree.BurnTimer, dur);
                        }
                        if (!tree.HasStump)
                        {
                            tree.HasStump = true;
                            SpawnSplinteredStump(in tree, tree.CharAmount, intensity >= 0.65f ? 0.85f : 0f);
                        }
                    }
                    else if (normDist < 0.86f)
                    {
                        // Mid ring: strips 45-90% foliage, chars wood; ~42% snap into standing charred matchsticks
                        float strip = (0.48f + 0.42f * falloff) * (0.78f + 0.42f * h);
                        tree.FoliageHealth = MathF.Max(0f, tree.FoliageHealth - strip);
                        tree.CharAmount = Math.Clamp(tree.CharAmount + (0.42f + 0.36f * falloff), 0f, 1f);
                        tree.FallDirX = dirX;
                        tree.FallDirZ = dirZ;

                        if (h > 0.72f && intensity >= 0.70f)
                        {
                            tree.FallTargetAngle = MathF.Max(tree.FallTargetAngle, 1.42f + h * 0.12f);
                            tree.FallAngularVel = MathF.Max(tree.FallAngularVel, 1.3f);
                            if (!tree.HasStump)
                            {
                                tree.HasStump = true;
                                SpawnSplinteredStump(in tree, tree.CharAmount, 0.65f);
                            }
                        }
                        else if (h > 0.30f && intensity >= 0.65f && tree.FallTargetAngle < 0.8f)
                        {
                            // Shear upper trunk into a jagged standing charred matchstick with slight blast lean
                            tree.IsSnapped = true;
                            tree.FoliageHealth = MathF.Min(tree.FoliageHealth, 0.08f);
                            float leanAngle = (0.08f + 0.22f * falloff) * (0.5f + 0.7f * h);
                            tree.FallTargetAngle = MathF.Max(tree.FallTargetAngle, leanAngle);
                            tree.FallAngularVel = MathF.Max(tree.FallAngularVel, 1.0f);
                        }
                        else
                        {
                            float leanAngle = (0.12f + 0.26f * falloff) * (0.6f + 0.6f * h);
                            tree.FallTargetAngle = MathF.Max(tree.FallTargetAngle, leanAngle);
                            tree.FallAngularVel = MathF.Max(tree.FallAngularVel, 0.9f);
                        }

                        if (h > 0.42f && intensity >= 0.60f)
                        {
                            float dur = 12f + h * 11f;
                            tree.BurnDuration = MathF.Max(tree.BurnDuration, dur);
                            tree.BurnTimer = MathF.Max(tree.BurnTimer, dur);
                        }
                    }
                    else
                    {
                        // Outer scorched edge: partial leaf loss and grim ash/soot darkening
                        tree.FoliageHealth = MathF.Max(0.14f, tree.FoliageHealth - (0.20f + 0.24f * h) * intensity);
                        tree.CharAmount = Math.Clamp(tree.CharAmount + (0.22f + 0.22f * h) * intensity, 0f, 1f);
                    }

                    if (wasUndamaged) _damagedTreeCount++;
                    if (!wasFallen && tree.FallTargetAngle > 0.8f) _fallenTreeCount++;

                    WriteTreeCustomData(in tree);
                    if (tree.FallAngle < tree.FallTargetAngle - 0.005f || tree.BurnTimer > 0f)
                    {
                        ActivateOrSettleTree(t);
                    }

                    if (tree.BurnTimer > 4f && plumesSpawned < 4)
                    {
                        SpawnSmokePlume(new Vector3(tree.X, tree.Y + 1.1f, tree.Z), tree.BurnTimer, 0.95f + h * 0.60f, h);
                        plumesSpawned++;
                    }
                    if (burstsSpawned < 4 && normDist < 0.82f)
                    {
                        SpawnLeafBurst(
                            new Vector3(tree.X, tree.Y + (tree.Kind == 1 ? 6.0f : 4.5f), tree.Z),
                            new Vector3(dirX * 5.2f, 4.2f, dirZ * 5.2f),
                            scorched: tree.CharAmount > 0.40f,
                            seed: h);
                        burstsSpawned++;
                    }

                    affected++;
                }
            }
        }

        // Stamp a broad charred blast-crater & ash decal on the ground only when blast is near ground level
        if (affected > 0 && intensity >= 0.50f)
        {
            float gy = _sampleHeight?.Invoke(bx, bz) ?? by;
            if (MathF.Abs(by - gy) <= radius * 0.85f)
            {
                SpawnScorchDecal(bx, bz, radius * (1.25f + 0.30f * intensity), intensity);
                // Central crater smoke column even if trees were blown clear of the epicenter
                if (plumesSpawned < 2)
                {
                    SpawnSmokePlume(new Vector3(bx, gy + 0.7f, bz), 18f * intensity, 1.15f, Hash01(bx, bz));
                }
            }
        }

        return affected;
    }

    public void Update(double delta)
    {
        float dt = (float)Math.Clamp(delta, 0.0, 0.1);
        if (dt <= 0f) return;

        // 1. Advance only active falling or burning trees (0 work when forest is idle)
        for (int i = _activeTreeCount - 1; i >= 0; i--)
        {
            int treeIdx = _activeTreeIndices[i];
            ref TreeRecord tree = ref _trees[treeIdx];
            bool stillActive = false;

            if (tree.FallAngle < tree.FallTargetAngle)
            {
                tree.FallAngularVel += 4.6f * dt;
                tree.FallAngle += tree.FallAngularVel * dt;
                if (tree.FallAngle >= tree.FallTargetAngle)
                {
                    tree.FallAngle = tree.FallTargetAngle;
                    tree.FallAngularVel = 0f;
                }
                else
                {
                    stillActive = true;
                }
                WriteTreeTransform(in tree);
            }

            if (tree.BurnTimer > 0f)
            {
                tree.BurnTimer = MathF.Max(0f, tree.BurnTimer - dt);
                tree.CharAmount = MathF.Min(1f, tree.CharAmount + 0.035f * dt);
                tree.FoliageHealth = MathF.Max(0f, tree.FoliageHealth - 0.050f * dt);
                WriteTreeCustomData(in tree);
                if (tree.BurnTimer > 0f)
                {
                    stillActive = true;
                }
            }

            if (!stillActive)
            {
                tree.IsActive = false;
                _activeTreeIndices[i] = _activeTreeIndices[_activeTreeCount - 1];
                _activeTreeCount--;
            }
        }

        UpdateScorchHeat(dt);
        UpdateSmokeAndFlamePlumes(dt);
        UpdateLeafBursts(dt);
    }

    public void ResetAll()
    {
        for (int i = 0; i < _trees.Length; i++)
        {
            ref TreeRecord tree = ref _trees[i];
            if (tree.CharAmount > 0f || tree.FoliageHealth < 1f || tree.FallAngle > 0f || tree.BurnTimer > 0f || tree.IsSnapped || tree.HasStump)
            {
                tree.CharAmount = 0f;
                tree.BurnTimer = 0f;
                tree.BurnDuration = 0f;
                tree.FoliageHealth = 1f;
                tree.FallAngle = 0f;
                tree.FallTargetAngle = 0f;
                tree.FallAngularVel = 0f;
                tree.IsSnapped = false;
                tree.HasStump = false;
                tree.IsActive = false;
                WriteTreeTransform(in tree);
                WriteTreeCustomData(in tree);
            }
        }
        _activeTreeCount = 0;
        _damagedTreeCount = 0;
        _fallenTreeCount = 0;
        _lastProcessedEventId = 0;

        for (int i = 0; i < MaxSmokePlumes; i++) _plumes[i].Active = false;
        for (int i = 0; i < MaxLeafBursts; i++) _bursts[i].Active = false;
        for (int i = 0; i < MaxScorchDecals; i++) _scorches[i].Active = false;
        _activeScorchCount = 0;
        _nextScorchCursor = 0;
        _activeStumpCount = 0;
        _nextStumpCursor = 0;

        if (_smokeMultiMesh is not null) _smokeMultiMesh.VisibleInstanceCount = 0;
        if (_smokeMultiMeshInstance is not null) _smokeMultiMeshInstance.Visible = false;
        if (_sparkMultiMesh is not null) _sparkMultiMesh.VisibleInstanceCount = 0;
        if (_sparkMultiMeshInstance is not null) _sparkMultiMeshInstance.Visible = false;
        if (_leafMultiMesh is not null) _leafMultiMesh.VisibleInstanceCount = 0;
        if (_leafMultiMeshInstance is not null) _leafMultiMeshInstance.Visible = false;
        for (int i = 0; i < MaxScorchDecals; i++)
        {
            if (_scorchDecals[i] is Decal d && GodotObject.IsInstanceValid(d))
            {
                d.Visible = false;
                d.EmissionEnergy = 0f;
            }
        }
        if (_stumpMultiMesh is not null) _stumpMultiMesh.VisibleInstanceCount = 0;
        if (_stumpMultiMeshInstance is not null) _stumpMultiMeshInstance.Visible = false;
    }

    private void ActivateOrSettleTree(int treeIndex)
    {
        ref TreeRecord tree = ref _trees[treeIndex];
        if (tree.IsActive) return;

        if (_activeTreeCount < MaxActiveTrees)
        {
            tree.IsActive = true;
            _activeTreeIndices[_activeTreeCount++] = treeIndex;
            return;
        }

        // Pool capacity reached: settle tree directly to its completed post-damage state so it never sticks half-fallen or burning forever
        if (tree.FallAngle < tree.FallTargetAngle)
        {
            tree.FallAngle = tree.FallTargetAngle;
            tree.FallAngularVel = 0f;
            WriteTreeTransform(in tree);
        }
        if (tree.BurnTimer > 0f)
        {
            tree.CharAmount = MathF.Min(1f, tree.CharAmount + 0.35f);
            tree.FoliageHealth = MathF.Max(0f, tree.FoliageHealth - 0.45f);
            tree.BurnTimer = 0f;
            tree.BurnDuration = 0f;
            WriteTreeCustomData(in tree);
        }
    }

    private MultiMesh GetMultiMesh(in TreeRecord tree) => tree.Kind switch
    {
        1 => _coniferMeshes[tree.MultiMeshIndex],
        2 => _understoryMeshes[tree.MultiMeshIndex],
        _ => _deciduousMeshes[tree.MultiMeshIndex]
    };

    private void WriteTreeTransform(in TreeRecord tree)
    {
        MultiMesh mm = GetMultiMesh(in tree);
        Basis basis = Basis.Identity
            .Rotated(Vector3.Up, tree.BaseYaw)
            .Rotated(Vector3.Right, tree.BaseLeanX)
            .Rotated(Vector3.Back, tree.BaseLeanZ)
            .Scaled(Vector3.One * tree.BaseScale);
        if (tree.FallAngle > 0.001f)
        {
            Vector3 fallAxis = new(-tree.FallDirZ, 0f, tree.FallDirX);
            if (fallAxis.LengthSquared() > 1e-4f)
            {
                basis = new Basis(fallAxis.Normalized(), tree.FallAngle) * basis;
            }
        }
        // When a felled tree breaks away from its root stump, shift it slightly along fall dir so trunk rests on ground beside the stump
        float fallSin = MathF.Sin(tree.FallAngle);
        float shiftOut = tree.HasStump ? fallSin * 1.15f : 0f;
        float sink = fallSin * 0.22f;
        Vector3 pos = new(tree.X + tree.FallDirX * shiftOut, tree.Y - sink, tree.Z + tree.FallDirZ * shiftOut);
        mm.SetInstanceTransform(tree.InstanceIndex, new Transform3D(basis, pos));
    }

    private void WriteTreeCustomData(in TreeRecord tree)
    {
        MultiMesh mm = GetMultiMesh(in tree);
        float burnGlow = tree.BurnDuration > 0.1f ? Math.Clamp(tree.BurnTimer / tree.BurnDuration, 0f, 1f) : 0f;
        float encodedHue = tree.IsSnapped ? -tree.HueVar : tree.HueVar;
        mm.SetInstanceCustomData(tree.InstanceIndex, new Color(encodedHue, tree.CharAmount, burnGlow, tree.FoliageHealth));
    }

    private void SpawnSplinteredStump(in TreeRecord tree, float charAmt, float burnGlow)
    {
        if (_stumpMultiMesh is null || _stumpMultiMeshInstance is null) return;
        int idx = _nextStumpCursor;
        _nextStumpCursor = (_nextStumpCursor + 1) % MaxStumps;
        if (_activeStumpCount < MaxStumps) _activeStumpCount++;

        float scaleY = tree.BaseScale * (0.75f + 0.60f * Hash01(tree.X, tree.Z));
        Basis b = Basis.Identity
            .Rotated(Vector3.Up, tree.BaseYaw)
            .Scaled(new Vector3(tree.BaseScale, scaleY, tree.BaseScale));
        _stumpMultiMesh.SetInstanceTransform(idx, new Transform3D(b, new Vector3(tree.X, tree.Y, tree.Z)));
        _stumpMultiMesh.SetInstanceCustomData(idx, new Color(tree.HueVar, Math.Clamp(charAmt, 0.35f, 1f), burnGlow, 0f));
        _stumpMultiMesh.VisibleInstanceCount = _activeStumpCount;
        _stumpMultiMeshInstance.Visible = true;
    }

    private void SpawnScorchDecal(float wx, float wz, float diameter, float intensity)
    {
        int idx = _nextScorchCursor;
        _nextScorchCursor = (_nextScorchCursor + 1) % MaxScorchDecals;
        if (_activeScorchCount < MaxScorchDecals) _activeScorchCount++;

        Decal? decal = _scorchDecals[idx];
        if (decal is null || !GodotObject.IsInstanceValid(decal)) return;

        float gy = _sampleHeight?.Invoke(wx, wz) ?? 0f;
        float yaw = Hash01(wx * 0.31f, wz * 0.27f) * MathF.Tau;
        float size = Math.Clamp(diameter, 18f, 52f);
        float heat = intensity >= 0.65f ? 0.90f : 0.35f;
        float strength = Math.Clamp(0.88f + 0.10f * intensity, 0.78f, 0.98f);

        decal.Position = new Vector3(wx, gy, wz);
        decal.Rotation = new Vector3(0f, yaw, 0f);
        // Generous Y projection box (14 m) wraps smoothly over steep hills and gullies with zero flat-quad clipping
        decal.Size = new Vector3(size, 14.0f, size);
        decal.AlbedoMix = strength;
        decal.EmissionEnergy = heat * 1.15f;
        decal.Visible = true;
        _scorches[idx] = new ScorchDecal { Heat = heat, Strength = strength, Active = true };
    }

    private void UpdateScorchHeat(float dt)
    {
        if (_activeScorchCount == 0) return;
        for (int i = 0; i < _activeScorchCount; i++)
        {
            ref ScorchDecal s = ref _scorches[i];
            if (!s.Active || s.Heat <= 0.001f) continue;
            s.Heat = MathF.Max(0f, s.Heat - dt * 0.09f);
            if (_scorchDecals[i] is Decal d && GodotObject.IsInstanceValid(d))
            {
                d.EmissionEnergy = s.Heat * 1.15f;
            }
        }
    }

    private void SpawnSmokePlume(Vector3 pos, float lifetime, float scale, float seed)
    {
        int idx = _nextPlumeCursor;
        _nextPlumeCursor = (_nextPlumeCursor + 1) % MaxSmokePlumes;
        _plumes[idx] = new SmokePlume
        {
            BasePos = pos,
            Age = 0f,
            Lifetime = Math.Clamp(lifetime, 8f, 30f),
            Scale = scale,
            Seed = seed,
            Active = true
        };
    }

    private void SpawnLeafBurst(Vector3 origin, Vector3 velBias, bool scorched, float seed)
    {
        int idx = _nextBurstCursor;
        _nextBurstCursor = (_nextBurstCursor + 1) % MaxLeafBursts;
        _bursts[idx] = new LeafBurst
        {
            Origin = origin,
            VelocityBias = velBias,
            Age = 0f,
            Duration = 2.6f,
            Seed = seed,
            Scorched = scorched,
            Active = true
        };
    }

    private void UpdateSmokeAndFlamePlumes(float dt)
    {
        if (_smokeMultiMesh is null || _smokeMultiMeshInstance is null) return;
        int smokeVisible = 0;
        int sparkVisible = 0;

        for (int p = 0; p < MaxSmokePlumes; p++)
        {
            ref SmokePlume plume = ref _plumes[p];
            if (!plume.Active) continue;
            plume.Age += dt;
            if (plume.Age >= plume.Lifetime)
            {
                plume.Active = false;
                continue;
            }

            float lifeFrac = plume.Age / plume.Lifetime;
            float lifeFade = 1f - MathF.Pow(lifeFrac, 1.55f);
            // Active flames and sparks burn out by ~58% of plume lifetime; remaining 42% lingers as quiet smoldering ash smoke
            float flameFade = Math.Clamp(1f - lifeFrac / 0.58f, 0f, 1f);
            float smolderMix = Math.Clamp((lifeFrac - 0.50f) / 0.40f, 0f, 1f);

            // Billowing dark charcoal/soot combat smoke transitioning into thinner grey smoldering haze
            for (int k = 0; k < PuffsPerPlume; k++)
            {
                float cycle = (plume.Age * (0.22f - 0.05f * smolderMix) + k / (float)PuffsPerPlume + plume.Seed) % 1f;
                float rise = cycle * (21.0f - 6.0f * smolderMix) * plume.Scale;
                float driftX = cycle * 9.5f + MathF.Sin(plume.Age * 1.05f + k * 1.9f + plume.Seed * 6f) * 1.8f;
                float driftZ = cycle * 4.2f + MathF.Cos(plume.Age * 0.85f + k * 2.3f) * 1.3f;

                float puffScale = (0.85f + MathF.Pow(cycle, 0.82f) * (3.15f - 0.65f * smolderMix)) * plume.Scale;
                float env = MathF.Sin(MathF.Pow(cycle, 0.72f) * MathF.PI);
                float alpha = env * (0.76f - 0.24f * smolderMix) * lifeFade;
                // Dark soot core during active blaze, shifting to softer grey ash smoke while smoldering out
                float sootLum = (0.042f + 0.085f * smolderMix) + cycle * 0.075f;
                Color col = new(sootLum, sootLum * 0.98f, sootLum * 0.96f, alpha);

                Vector3 pos = plume.BasePos + new Vector3(driftX, rise, driftZ);
                _smokeMultiMesh.SetInstanceTransform(smokeVisible, new Transform3D(Basis.Identity.Scaled(Vector3.One * puffScale), pos));
                _smokeMultiMesh.SetInstanceColor(smokeVisible, col);
                smokeVisible++;
            }

            // Ground-hugging flickering fire tongues + tiny rising glowing embers/sparks (extinguish before smolder tail)
            if (_sparkMultiMesh is not null && flameFade > 0.02f)
            {
                for (int s = 0; s < SparksPerPlume; s++)
                {
                    bool isFlameTongue = s < 2;
                    float sCycle = (plume.Age * (isFlameTongue ? 1.45f : 0.62f) + s * 0.27f + plume.Seed * 3.1f) % 1f;
                    float flicker = 0.75f + 0.25f * MathF.Sin(plume.Age * 16f + s * 4.2f + plume.Seed * 11f);
                    Vector3 sPos;
                    Vector3 sScale;
                    Color sCol;

                    if (isFlameTongue)
                    {
                        float ox = (s == 0 ? 0.55f : -0.60f) * MathF.Cos(plume.Seed * MathF.Tau) * plume.Scale;
                        float oz = (s == 0 ? 0.45f : -0.50f) * MathF.Sin(plume.Seed * MathF.Tau) * plume.Scale;
                        sPos = plume.BasePos + new Vector3(ox + sCycle * 0.6f, 0.25f + sCycle * 1.85f * plume.Scale, oz + sCycle * 0.3f);
                        float w = (1.05f - sCycle * 0.55f) * plume.Scale * (0.55f + 0.45f * flameFade);
                        float h = (1.15f + sCycle * 0.95f) * plume.Scale * (0.50f + 0.50f * flameFade);
                        sScale = new Vector3(w, h, w);
                        float a = MathF.Sin(sCycle * MathF.PI) * 0.72f * flameFade * flicker;
                        sCol = new Color(1.35f, 0.48f - sCycle * 0.24f, 0.06f, a);
                    }
                    else
                    {
                        // Small crisp rising glowing ember spark drifting inside the dark smoke plume
                        float rise = 1.2f + sCycle * 15.5f * plume.Scale;
                        float dx = sCycle * 7.8f + MathF.Sin(plume.Age * 4.5f + s * 3.1f + plume.Seed * 9f) * 1.4f;
                        float dz = sCycle * 3.4f + MathF.Cos(plume.Age * 3.8f + s * 2.7f) * 1.1f;
                        sPos = plume.BasePos + new Vector3(dx, rise, dz);
                        float sz = (0.20f + 0.12f * (1f - sCycle)) * plume.Scale;
                        sScale = new Vector3(sz, sz, sz);
                        float a = (1f - sCycle) * 0.92f * flameFade * flicker;
                        sCol = new Color(1.85f, 0.72f, 0.14f, a);
                    }

                    _sparkMultiMesh.SetInstanceTransform(sparkVisible, new Transform3D(Basis.Identity.Scaled(sScale), sPos));
                    _sparkMultiMesh.SetInstanceColor(sparkVisible, sCol);
                    sparkVisible++;
                }
            }
        }

        _smokeMultiMesh.VisibleInstanceCount = smokeVisible;
        _smokeMultiMeshInstance.Visible = smokeVisible > 0;
        if (_sparkMultiMesh is not null && _sparkMultiMeshInstance is not null)
        {
            _sparkMultiMesh.VisibleInstanceCount = sparkVisible;
            _sparkMultiMeshInstance.Visible = sparkVisible > 0;
        }
    }

    private void UpdateLeafBursts(float dt)
    {
        if (_leafMultiMesh is null || _leafMultiMeshInstance is null) return;
        int visible = 0;

        for (int b = 0; b < MaxLeafBursts; b++)
        {
            ref LeafBurst burst = ref _bursts[b];
            if (!burst.Active) continue;
            burst.Age += dt;
            if (burst.Age >= burst.Duration)
            {
                burst.Active = false;
                continue;
            }

            float t = burst.Age;
            float normT = t / burst.Duration;
            float fade = 1f - normT * normT;

            for (int k = 0; k < LeavesPerBurst; k++)
            {
                float a = (k * 2.39996f) + burst.Seed * MathF.Tau;
                float radialSpeed = 2.6f + (k % 5) * 1.05f;
                float vx = MathF.Cos(a) * radialSpeed + burst.VelocityBias.X * 0.55f;
                float vz = MathF.Sin(a) * radialSpeed + burst.VelocityBias.Z * 0.55f;
                float vy = 2.9f + (k % 4) * 1.25f + burst.VelocityBias.Y * 0.4f;

                float drag = 1f - MathF.Exp(-t * 1.35f);
                float px = burst.Origin.X + vx * drag * 1.45f + MathF.Sin(t * 5.2f + k) * 0.55f;
                float pz = burst.Origin.Z + vz * drag * 1.45f + MathF.Cos(t * 4.4f + k) * 0.55f;
                float py = MathF.Max(burst.Origin.Y - 4.5f, burst.Origin.Y + vy * drag * 0.85f - 2.0f * t * t * 0.5f);

                float scale = (0.55f + (k % 3) * 0.28f) * MathF.Max(0.25f, fade);
                Basis rot = Basis.Identity
                    .Rotated(Vector3.Up, a + t * 4.5f)
                    .Rotated(Vector3.Right, t * 5.8f + k)
                    .Scaled(Vector3.One * scale);
                Color col = burst.Scorched
                    ? new Color(0.18f, 0.14f, 0.09f, 1.0f)
                    : new Color(0.28f, 0.42f, 0.20f, 1.0f);

                _leafMultiMesh.SetInstanceTransform(visible, new Transform3D(rot, new Vector3(px, py, pz)));
                _leafMultiMesh.SetInstanceColor(visible, col);
                visible++;
            }
        }

        _leafMultiMesh.VisibleInstanceCount = visible;
        _leafMultiMeshInstance.Visible = visible > 0;
    }

    private static float Hash01(float x, float z)
    {
        float v = MathF.Sin(x * 12.9898f + z * 78.233f) * 43758.5453f;
        return v - MathF.Floor(v);
    }
}
