using System.Numerics;
using System.Text.RegularExpressions;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Options;

static class MeshExport
{
    public static string Norm(string s) => Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]", "");

    public static USkeletalMesh LoadSkeletal(DefaultFileProvider provider, string asset)
    {
        var path = Game.PackagePath(asset);
        return provider.LoadPackageObject<USkeletalMesh>(path + "." + Path.GetFileName(path));
    }

    public record Extracted(Glb.MeshData Mesh, string[] MaterialPaths, SkeletalMeshDto Dto);

    /// Converts LOD0 to glTF space. `ueTransform` (UE space, row-vector) is applied first, e.g. to re-base hair.
    /// UE (X fwd, Y right, Z up, cm, left-handed) -> glTF (Y up, m, right-handed): (x, z, y) / 100.
    /// UE's winding + the Y/Z swap already gives glTF's counter-clockwise front faces.
    /// `skipMaterial`: drop sections whose material slot matches (e.g. hidden physics proxies).
    public static Extracted Extract(USkeletalMesh mesh, Matrix4x4? ueTransform = null, Func<string, bool>? skipMaterial = null)
    {
        var dto = new SkeletalMeshDto(mesh, EMeshQuality.Highest, ENaniteMeshFormat.NoNanite, false);
        var lod = dto.LODs[0];
        int nv = lod.Vertices.Length;
        var pos = new float[nv * 3]; var nrm = new float[nv * 3]; var uv = new float[nv * 2];
        var M = ueTransform ?? Matrix4x4.Identity;
        for (int i = 0; i < nv; i++)
        {
            var v = lod.Vertices[i];
            var p = Vector3.Transform(new Vector3(v.Position.X, v.Position.Y, v.Position.Z), M);
            var n = Vector3.TransformNormal(new Vector3(v.Normal.X, v.Normal.Y, v.Normal.Z), M);
            n = n.LengthSquared() < 1e-12f ? Vector3.UnitZ : Vector3.Normalize(n);
            pos[i * 3] = p.X * 0.01f; pos[i * 3 + 1] = p.Z * 0.01f; pos[i * 3 + 2] = p.Y * 0.01f;
            nrm[i * 3] = n.X; nrm[i * 3 + 1] = n.Z; nrm[i * 3 + 2] = n.Y;
            uv[i * 2] = v.Uv.U; uv[i * 2 + 1] = v.Uv.V;
        }
        var slotNames = dto.Materials.Select(m => m.SlotName).ToArray();
        var matPaths = dto.Materials.Select(m => m.Material?.ResolvedObject?.GetPathName() ?? "").ToArray();
        var sections = new List<Glb.Section>();
        // Sections the engine marks disabled are never drawn (e.g. cloth-physics proxies, whatever material they carry).
        var raw = mesh.LODModels?.FirstOrDefault()?.Sections;
        bool Disabled(int s) => raw != null && raw.Length == lod.Sections.Length && raw[s].bDisabled;
        for (int s = 0; s < lod.Sections.Length; s++)
        {
            if (Disabled(s)) continue;
            var sec = lod.Sections[s];
            var tri = new uint[sec.NumFaces * 3];
            Array.Copy(lod.Indices, sec.FirstIndex, tri, 0, tri.Length);
            var name = sec.MaterialIndex < slotNames.Length && slotNames[sec.MaterialIndex] is { } n && n != "None" ? n : $"Section_{s}";
            if (skipMaterial?.Invoke(name) == true) continue;
            sections.Add(new Glb.Section(tri, name));
        }
        return new Extracted(new Glb.MeshData(pos, nrm, uv, sections), matPaths, dto);
    }

    /// Component-space reference transform of a bone (UE row-vector convention: child * parent * ...).
    public static Matrix4x4 BoneComponentSpace(USkeletalMesh mesh, string bone)
    {
        var info = mesh.ReferenceSkeleton.FinalRefBoneInfo;
        var pose = mesh.ReferenceSkeleton.FinalRefBonePose;
        int i = Array.FindIndex(info, b => string.Equals(b.Name.Text, bone, StringComparison.OrdinalIgnoreCase));
        if (i < 0) throw new InvalidOperationException($"{mesh.Name} has no bone '{bone}'");
        var cs = Matrix4x4.Identity;
        while (i >= 0)
        {
            var t = pose[i];
            var local = Matrix4x4.CreateScale(t.Scale3D.X, t.Scale3D.Y, t.Scale3D.Z)
                      * Matrix4x4.CreateFromQuaternion(new Quaternion(t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W))
                      * Matrix4x4.CreateTranslation(t.Translation.X, t.Translation.Y, t.Translation.Z);
            cs *= local;
            i = info[i].ParentIndex;
        }
        return cs;
    }

    /// Morph targets of LOD0, filtered by normalized name (null = all), in glTF space.
    public static List<Glb.Morph> Morphs(USkeletalMesh mesh, int vertexCount, Func<string, bool> keep)
    {
        mesh.PopulateMorphTargetVerticesData();
        var list = new List<Glb.Morph>();
        foreach (var ptr in mesh.MorphTargets)
        {
            var mt = ptr.Load<UMorphTarget>();
            var lm = mt?.MorphLODModels?.FirstOrDefault();
            if (mt == null || lm?.Vertices == null || lm.Vertices.Length == 0 || !keep(mt.Name)) continue;
            // sparse indices must be strictly increasing and unique
            var deltas = lm.Vertices.Where(d => d.SourceIdx < vertexCount).GroupBy(d => d.SourceIdx).Select(g => g.Last()).OrderBy(d => d.SourceIdx).ToArray();
            var idx = new int[deltas.Length]; var pos = new float[deltas.Length * 3]; var nrm = new float[deltas.Length * 3];
            for (int i = 0; i < deltas.Length; i++)
            {
                var d = deltas[i];
                idx[i] = (int)d.SourceIdx;
                pos[i * 3] = d.PositionDelta.X * 0.01f; pos[i * 3 + 1] = d.PositionDelta.Z * 0.01f; pos[i * 3 + 2] = d.PositionDelta.Y * 0.01f;
                nrm[i * 3] = d.TangentZDelta.X; nrm[i * 3 + 1] = d.TangentZDelta.Z; nrm[i * 3 + 2] = d.TangentZDelta.Y;
            }
            list.Add(new Glb.Morph(mt.Name, idx, pos, nrm));
        }
        return list;
    }

    public static IEnumerable<string> MorphNames(USkeletalMesh mesh)
    {
        foreach (var ptr in mesh.MorphTargets) if (ptr.Load<UMorphTarget>() is { } mt) yield return mt.Name;
    }
}
