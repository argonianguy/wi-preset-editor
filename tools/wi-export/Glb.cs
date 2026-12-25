using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

/// Minimal glTF 2.0 binary writer: one mesh, one primitive per section, optional sparse morph targets.
static class Glb
{
    public record Section(uint[] Indices, string Material);
    public record Morph(string Name, int[] Idx, float[] Pos, float[] Nrm);
    public record MeshData(float[] Pos, float[] Nrm, float[] Uv, List<Section> Sections)
    {
        public int VertexCount => Pos.Length / 3;
    }

    public static void Write(string path, string name, MeshData mesh, IReadOnlyList<Morph>? morphs = null)
    {
        morphs ??= [];
        int nv = mesh.VertexCount;
        var bin = new MemoryStream();
        var bufferViews = new JsonArray();
        var accessors = new JsonArray();

        int AddView(ReadOnlySpan<byte> data, int? target = null)
        {
            while (bin.Length % 4 != 0) bin.WriteByte(0);
            var v = new JsonObject { ["buffer"] = 0, ["byteOffset"] = bin.Length, ["byteLength"] = data.Length };
            if (target != null) v["target"] = target;
            bin.Write(data);
            bufferViews.Add(v);
            return bufferViews.Count - 1;
        }
        int AddAccessor(JsonObject a) { accessors.Add(a); return accessors.Count - 1; }

        var (pmin, pmax) = MinMax(mesh.Pos, false);
        int accPos = AddAccessor(new JsonObject { ["bufferView"] = AddView(Bytes(mesh.Pos), 34962), ["componentType"] = 5126, ["count"] = nv, ["type"] = "VEC3", ["min"] = pmin, ["max"] = pmax });
        int accNrm = AddAccessor(new JsonObject { ["bufferView"] = AddView(Bytes(mesh.Nrm), 34962), ["componentType"] = 5126, ["count"] = nv, ["type"] = "VEC3" });
        int accUv = AddAccessor(new JsonObject { ["bufferView"] = AddView(Bytes(mesh.Uv), 34962), ["componentType"] = 5126, ["count"] = nv, ["type"] = "VEC2" });

        var targets = new JsonArray();
        foreach (var m in morphs)
        {
            int iv = AddView(Bytes(m.Idx.Select(x => (uint)x).ToArray()));
            JsonObject Sparse(float[] vals, bool withMinMax)
            {
                var a = new JsonObject
                {
                    ["componentType"] = 5126, ["count"] = nv, ["type"] = "VEC3",
                    ["sparse"] = new JsonObject
                    {
                        ["count"] = m.Idx.Length,
                        ["indices"] = new JsonObject { ["bufferView"] = iv, ["componentType"] = 5125 },
                        ["values"] = new JsonObject { ["bufferView"] = AddView(Bytes(vals)) },
                    },
                };
                if (withMinMax) { var (mn, mx) = MinMax(vals, true); a["min"] = mn; a["max"] = mx; }
                return a;
            }
            targets.Add(new JsonObject { ["POSITION"] = AddAccessor(Sparse(m.Pos, true)), ["NORMAL"] = AddAccessor(Sparse(m.Nrm, false)) });
        }

        var materials = new JsonArray();
        var matIndex = new Dictionary<string, int>();
        var primitives = new JsonArray();
        foreach (var sec in mesh.Sections)
        {
            if (sec.Indices.Length == 0) continue;
            int accIdx = AddAccessor(new JsonObject { ["bufferView"] = AddView(Bytes(sec.Indices), 34963), ["componentType"] = 5125, ["count"] = sec.Indices.Length, ["type"] = "SCALAR" });
            if (!matIndex.TryGetValue(sec.Material, out var mi))
            {
                materials.Add(new JsonObject { ["name"] = sec.Material, ["pbrMetallicRoughness"] = new JsonObject { ["baseColorFactor"] = new JsonArray(0.8, 0.65, 0.55, 1.0), ["metallicFactor"] = 0.0, ["roughnessFactor"] = 0.6 } });
                mi = matIndex[sec.Material] = materials.Count - 1;
            }
            var prim = new JsonObject
            {
                ["attributes"] = new JsonObject { ["POSITION"] = accPos, ["NORMAL"] = accNrm, ["TEXCOORD_0"] = accUv },
                ["indices"] = accIdx, ["material"] = mi, ["mode"] = 4,
            };
            if (targets.Count > 0) prim["targets"] = targets.DeepClone();
            primitives.Add(prim);
        }

        var meshJson = new JsonObject { ["name"] = name, ["primitives"] = primitives };
        if (morphs.Count > 0)
        {
            meshJson["weights"] = new JsonArray(morphs.Select(_ => JsonValue.Create(0.0)).ToArray<JsonNode?>());
            meshJson["extras"] = new JsonObject { ["targetNames"] = new JsonArray(morphs.Select(m => JsonValue.Create(m.Name)).ToArray<JsonNode?>()) };
        }
        while (bin.Length % 4 != 0) bin.WriteByte(0);
        var gltf = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "wi-export (CUE4Parse)" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0) }),
            ["nodes"] = new JsonArray(new JsonObject { ["name"] = name, ["mesh"] = 0 }),
            ["meshes"] = new JsonArray(meshJson),
            ["materials"] = materials,
            ["accessors"] = accessors,
            ["bufferViews"] = bufferViews,
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = bin.Length }),
        };
        var json = Encoding.UTF8.GetBytes(gltf.ToJsonString());
        var jsonPad = (4 - json.Length % 4) % 4;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write(0x46546C67u); w.Write(2u); w.Write((uint)(12 + 8 + json.Length + jsonPad + 8 + bin.Length));
        w.Write((uint)(json.Length + jsonPad)); w.Write(0x4E4F534Au); w.Write(json); for (int i = 0; i < jsonPad; i++) w.Write((byte)' ');
        w.Write((uint)bin.Length); w.Write(0x004E4942u); w.Flush(); bin.Position = 0; bin.CopyTo(fs);
    }

    static byte[] Bytes<T>(T[] a) where T : struct => MemoryMarshal.AsBytes(a.AsSpan()).ToArray();

    static (JsonArray min, JsonArray max) MinMax(float[] v, bool includeZero)
    {
        float[] mn = includeZero ? new float[3] : [float.MaxValue, float.MaxValue, float.MaxValue];
        float[] mx = includeZero ? new float[3] : [float.MinValue, float.MinValue, float.MinValue];
        for (int i = 0; i < v.Length; i++) { mn[i % 3] = Math.Min(mn[i % 3], v[i]); mx[i % 3] = Math.Max(mx[i % 3], v[i]); }
        return (new JsonArray(mn.Select(x => JsonValue.Create(x)).ToArray<JsonNode?>()), new JsonArray(mx.Select(x => JsonValue.Create(x)).ToArray<JsonNode?>()));
    }
}
