using CUE4Parse.FileProvider;
using Newtonsoft.Json;

static class Inspect
{
    // meshinfo <skeletal mesh> : vertex bounds, skeleton, root bones, sections
    public static int MeshInfo(DefaultFileProvider provider, string asset)
    {
        var path = Game.PackagePath(asset);
        var mesh = provider.LoadPackageObject<CUE4Parse.UE4.Assets.Exports.SkeletalMesh.USkeletalMesh>(path + "." + Path.GetFileName(path));
        using var dto = new CUE4Parse_Conversion.Dto.SkeletalMeshDto(mesh, CUE4Parse_Conversion.Options.EMeshQuality.Highest, CUE4Parse_Conversion.Options.ENaniteMeshFormat.NoNanite, false);
        var v = dto.LODs[0].Vertices;
        Console.WriteLine($"{Path.GetFileName(path)}: verts={v.Length} sections={dto.LODs[0].Sections.Length} morphs={mesh.MorphTargets.Length}");
        Console.WriteLine($"  skeleton={mesh.Skeleton?.Name} bones={mesh.ReferenceSkeleton.FinalRefBoneInfo.Length}");
        Console.WriteLine($"  bounds X[{v.Min(x => x.Position.X):F1},{v.Max(x => x.Position.X):F1}] Y[{v.Min(x => x.Position.Y):F1},{v.Max(x => x.Position.Y):F1}] Z[{v.Min(x => x.Position.Z):F1},{v.Max(x => x.Position.Z):F1}]");
        var bones = mesh.ReferenceSkeleton.FinalRefBoneInfo;
        var pose = mesh.ReferenceSkeleton.FinalRefBonePose;
        for (int i = 0; i < Math.Min(bones.Length, 6); i++) Console.WriteLine($"  bone[{i}] {bones[i].Name} parent={bones[i].ParentIndex} t={pose[i].Translation} r={pose[i].Rotation}");
        var infl = v.SelectMany(x => x.Influences ?? []).GroupBy(b => b.Bone).OrderByDescending(g => g.Count()).Take(4);
        Console.WriteLine("  top bones by weight: " + string.Join(", ", infl.Select(g => $"{bones[g.Key].Name}({g.Count()})")));
        foreach (var m in dto.Materials) Console.WriteLine($"  material {m.SlotName} {m.Material}");
        // engine section flags (disabled sections / cloth)
        var raw = mesh.LODModels?.FirstOrDefault()?.Sections ?? [];
        for (int s = 0; s < raw.Length; s++)
            Console.WriteLine($"  raw section {s}: mat={raw[s].MaterialIndex} tris={raw[s].NumTriangles} disabled={raw[s].bDisabled} cloth={raw[s].HasClothData} clothAsset={raw[s].CorrespondClothAssetIndex} clothSection={raw[s].CorrespondClothSectionIndex}");
        // per-section: triangle count, vertex bounds (UE cm) and UV range
        var lod = dto.LODs[0];
        for (int s = 0; s < lod.Sections.Length; s++)
        {
            var sec = lod.Sections[s];
            var ids = lod.Indices.Skip(sec.FirstIndex).Take(sec.NumFaces * 3).Distinct().Select(i => v[i]).ToList();
            if (ids.Count == 0) continue;
            var slot = sec.MaterialIndex < dto.Materials.Length ? dto.Materials[sec.MaterialIndex].SlotName : "?";
            Console.WriteLine($"  section {s} [{slot}] tris={sec.NumFaces} Z[{ids.Min(x => x.Position.Z):F0},{ids.Max(x => x.Position.Z):F0}] Y[{ids.Min(x => x.Position.Y):F0},{ids.Max(x => x.Position.Y):F0}] U[{ids.Min(x => x.Uv.U):F2},{ids.Max(x => x.Uv.U):F2}] V[{ids.Min(x => x.Uv.V):F2},{ids.Max(x => x.Uv.V):F2}]");
        }
        return 0;
    }

    // dump <asset> : print every export of a package as JSON
    public static int Dump(DefaultFileProvider provider, string asset)
    {
        var pkg = provider.LoadPackage(PackageFile(provider, asset));
        Console.WriteLine(JsonConvert.SerializeObject(pkg.GetExports(), Formatting.Indented));
        return 0;
    }

    // names <asset> : the package's whole name map (shows which assets and nodes it refers to)
    public static int Names(DefaultFileProvider provider, string asset)
    {
        var pkg = provider.LoadPackage(PackageFile(provider, asset));
        foreach (var n in pkg.NameMap) Console.WriteLine(n.Name);
        if (pkg is CUE4Parse.UE4.Assets.IoPackage io)          // IoStore imports are package ids, not names
            foreach (var ip in io.ImportedPackages.Value) Console.WriteLine("import: " + (ip?.Name ?? "?"));
        return 0;
    }

    // animinfo <anim> : length, additive type, which bones have keys, curves
    /// An asset's file: .uasset, or .umap for levels.
    static string PackageFile(DefaultFileProvider provider, string asset)
    {
        var p = Game.PackagePath(asset);
        return provider.Files.ContainsKey(p + ".umap") ? p + ".umap" : p + ".uasset";
    }

    public static int AnimInfo(DefaultFileProvider provider, string asset)
    {
        var path = Game.PackagePath(asset);
        var seq = provider.LoadPackageObject<CUE4Parse.UE4.Assets.Exports.Animation.UAnimSequence>(path + "." + Path.GetFileName(path));
        Console.WriteLine($"{Path.GetFileName(path)}: frames={seq.NumFrames} length={seq.SequenceLength:F2}s additive={seq.AdditiveAnimType} refPose={seq.RefPoseType} refSeq={seq.RefPoseSeq?.Name} refFrame={seq.RefFrameIndex}");
        var curves = seq.CompressedCurveNames ?? [];
        Console.WriteLine($"  curves: {curves.Length} {string.Join(", ", curves.Take(30).Select(c => c.DisplayName.Text))}");
        var set = CUE4Parse_Conversion.Animations.AnimConverter.ConvertAnims(seq);
        var cs = set.Sequences[0];
        var bones = set.Skeleton.ReferenceSkeleton.FinalRefBoneInfo;
        var moving = new List<string>();
        for (int j = 0; j < cs.Tracks.Count && j < bones.Length; j++)
        {
            var t = cs.Tracks[j];
            if (!t.HasKeys()) continue;
            bool rotMoves = t.KeyQuat.Length > 1 && t.KeyQuat.Any(q => Math.Abs(q.X - t.KeyQuat[0].X) + Math.Abs(q.Y - t.KeyQuat[0].Y) + Math.Abs(q.Z - t.KeyQuat[0].Z) + Math.Abs(q.W - t.KeyQuat[0].W) > 1e-3);
            bool posMoves = t.KeyPos.Length > 1 && t.KeyPos.Any(p => Math.Abs(p.X - t.KeyPos[0].X) + Math.Abs(p.Y - t.KeyPos[0].Y) + Math.Abs(p.Z - t.KeyPos[0].Z) > 1e-2);
            if (rotMoves || posMoves) moving.Add(bones[j].Name.Text + (posMoves ? "(t)" : ""));
        }
        Console.WriteLine($"  converted: frames={cs.NumFrames} fps={cs.FramesPerSecond} isAdditive={cs.IsAdditive} tracks={cs.Tracks.Count}");
        Console.WriteLine($"  moving bones ({moving.Count}): {string.Join(", ", moving.Take(60))}");
        return 0;
    }

    // refs <text> [folder] : list packages whose name map / imports mention <text>
    public static int Refs(DefaultFileProvider provider, string text, string folder)
    {
        folder = Game.PackagePath(folder);
        var files = provider.Files.Values
            .Where(f => f.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (f.Path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) || f.Path.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        Console.Error.WriteLine($"scanning {files.Count} packages under {folder}…");
        foreach (var f in files)
        {
            try
            {
                var pkg = provider.LoadPackage(f);
                var hits = pkg.NameMap.Select(n => n.Name ?? "").Where(n => n.Contains(text, StringComparison.OrdinalIgnoreCase)).Distinct().Take(5).ToList();
                if (hits.Count > 0) Console.WriteLine($"{f.Path}\t{string.Join(", ", hits)}");
            }
            catch (Exception e) { Console.Error.WriteLine($"  skip {f.Path}: {e.GetType().Name}"); }
        }
        return 0;
    }

    // morphinfo <mesh> <morph name> : how a morph target is stored in the cooked mesh (probe for patching)
    public static int MorphInfo(DefaultFileProvider provider, string meshPath, string morph)
    {
        var mp = Game.PackagePath(meshPath); var mesh = provider.LoadPackageObject<CUE4Parse.UE4.Assets.Exports.SkeletalMesh.USkeletalMesh>(mp + "." + Path.GetFileName(mp));
        foreach (var ptr in mesh.MorphTargets)
        {
            var mt = ptr.Load<CUE4Parse.UE4.Assets.Exports.Animation.UMorphTarget>();
            if (mt == null || !mt.Name.Equals(morph, StringComparison.OrdinalIgnoreCase)) continue;
            Console.WriteLine($"morph {mt.Name}: outer={mt.Outer?.Name} class={mt.Class?.Name}");
            var lods = mt.MorphLODModels ?? [];
            Console.WriteLine($"  LOD models: {lods.Length}");
            for (int i = 0; i < lods.Length; i++)
            {
                var l = lods[i];
                Console.WriteLine($"   LOD{i}: vertices={l.Vertices?.Length ?? -1} numBaseMeshVerts={l.NumBaseMeshVerts} sections=[{string.Join(",", l.SectionIndices ?? [])}] generated={l.bGeneratedByEngine}");
            }
            Console.WriteLine($"  compressed LOD0: {mt.TryGetCompressedLODModel(0, out var c)} {(c != null ? c.GetType().Name : "")}");
            mesh.PopulateMorphTargetVerticesData();
            var v0 = mt.MorphLODModels[0].Vertices ?? [];
            double sx = 0, sy = 0, sz = 0;
            foreach (var d in v0) { sx += d.PositionDelta.X; sy += d.PositionDelta.Y; sz += d.PositionDelta.Z; }
            Console.WriteLine($"  decoded LOD0: {v0.Length} deltas, sum cm ({sx:F3}, {sy:F3}, {sz:F3}), max |d| {(v0.Length > 0 ? v0.Max(d => d.PositionDelta.Size()) : 0):F3}");
            for (int i = 1; i < mt.MorphLODModels.Length; i++) Console.WriteLine($"  decoded LOD{i}: {mt.MorphLODModels[i].Vertices?.Length ?? 0} deltas");
        }
        return 0;
    }

    // namescan <names file> [folder] : which packages' name tables contain each name (exact, case-insensitive);
    // prints "name<TAB>count<TAB>first packages" for every name (count 0 = no package mentions it)
    public static int NameScan(DefaultFileProvider provider, string namesFile, string folder)
    {
        var names = File.ReadAllLines(namesFile).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var want = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in names) want[n] = n;
        var hits = names.ToDictionary(n => n, n => new List<string>(), StringComparer.OrdinalIgnoreCase);
        folder = Game.PackagePath(folder);
        var files = provider.Files.Values
            .Where(f => f.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (f.Path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) || f.Path.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        Console.Error.WriteLine($"scanning {files.Count} packages under {folder} for {names.Count} names…");
        int done = 0;
        foreach (var f in files)
        {
            try
            {
                var pkg = provider.LoadPackage(f);
                foreach (var n in pkg.NameMap.Select(x => x.Name ?? "").Distinct())
                    if (want.TryGetValue(n, out var key)) hits[key].Add(f.Path);
            }
            catch (Exception e) { Console.Error.WriteLine($"  skip {f.Path}: {e.GetType().Name}"); }
            if (++done % 2000 == 0) Console.Error.WriteLine($"  {done}/{files.Count}");
        }
        foreach (var n in names)
            Console.WriteLine($"{n}\t{hits[n].Count}\t{string.Join(" | ", hits[n])}");
        return 0;
    }

    // ls <folder> : list package paths under a folder
    public static int Ls(DefaultFileProvider provider, string folder)
    {
        folder = Game.PackagePath(folder);
        foreach (var p in provider.Files.Keys.Where(p => p.StartsWith(folder, StringComparison.OrdinalIgnoreCase)).OrderBy(p => p))
            Console.WriteLine(p);
        return 0;
    }
}
