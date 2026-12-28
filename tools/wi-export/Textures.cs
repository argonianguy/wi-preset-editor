using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion.Textures;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

/// Decodes game textures to web-friendly files (deduplicated) and resolves material texture parameters.
class TextureStore(DefaultFileProvider provider, string modelsDir, int maxSize)
{
    readonly Dictionary<string, string?> done = new(StringComparer.OrdinalIgnoreCase);

    /// Exported files (relative paths) whose alpha channel carries real data (saved as PNG).
    public readonly HashSet<string> WithAlpha = new(StringComparer.OrdinalIgnoreCase);

    /// Returns the file path relative to modelsDir, or null if the texture can't be exported.
    /// `png`: always lossless PNG (cut-out masks). `keepAlpha`: PNG only if the texture's alpha channel is used
    /// (e.g. hair-prop diffuse maps that carry their own cut-out), otherwise JPEG (which drops alpha).
    public string? Export(string texturePath, bool png = false, bool keepAlpha = false)
    {
        var pkg = Game.PackagePath(texturePath);
        var key = pkg + (png ? "#png" : keepAlpha ? "#auto" : "");
        if (done.TryGetValue(key, out var cached)) return cached;
        string? rel = null;
        try
        {
            if (pkg.StartsWith("Engine/", StringComparison.OrdinalIgnoreCase)) { done[key] = null; return null; }
            var tex = provider.LoadPackageObject<UTexture>(pkg + "." + Path.GetFileName(pkg));
            var c = TextureDecoder.Decode(tex, maxSize) ?? throw new InvalidOperationException("decode returned null");
            using var img = ToImage(c);
            if (img.Width > maxSize || img.Height > maxSize)
                img.Mutate(x => x.Resize(new ResizeOptions { Size = new Size(maxSize, maxSize), Mode = ResizeMode.Max }));
            bool alphaUsed = keepAlpha && HasAlpha(img);
            png |= alphaUsed;
            // keep the game folder path: different packs reuse the same file names (e.g. two hair packs both
            // ship a different "T_Hair_Alpha" atlas), so a flat folder would let one overwrite the other
            var gamePath = pkg.StartsWith("WickedIsland/Content/", StringComparison.OrdinalIgnoreCase) ? pkg["WickedIsland/Content/".Length..] : pkg;
            rel = $"tex/{gamePath}{(png ? ".png" : ".jpg")}";
            if (alphaUsed) WithAlpha.Add(rel);
            var outPath = Path.Combine(modelsDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            if (png) img.SaveAsPng(outPath);
            else img.SaveAsJpeg(outPath, new JpegEncoder { Quality = 90 });
        }
        catch (Exception e) { Console.Error.WriteLine($"  texture {pkg}: {e.GetType().Name} {e.Message}"); rel = null; }
        done[key] = rel;
        return rel;
    }

    // true when a meaningful share of pixels is not (nearly) opaque
    static bool HasAlpha(Image<Rgba32> img)
    {
        long low = 0, total = 0;
        img.ProcessPixelRows(rows =>
        {
            for (int y = 0; y < rows.Height; y += 4)
                foreach (var p in rows.GetRowSpan(y)) { total++; if (p.A < 200) low++; }
        });
        return total > 0 && low > total / 100;
    }

    static Image<Rgba32> ToImage(CTexture c)
    {
        var px = new Rgba32[c.Width * c.Height];
        var d = c.Data;
        switch (c.PixelFormat)
        {
            case EPixelFormat.PF_B8G8R8A8:
                for (int i = 0; i < px.Length; i++) px[i] = new Rgba32(d[i * 4 + 2], d[i * 4 + 1], d[i * 4], d[i * 4 + 3]);
                break;
            case EPixelFormat.PF_R8G8B8A8:
                for (int i = 0; i < px.Length; i++) px[i] = new Rgba32(d[i * 4], d[i * 4 + 1], d[i * 4 + 2], d[i * 4 + 3]);
                break;
            case EPixelFormat.PF_G8:
                for (int i = 0; i < px.Length; i++) px[i] = new Rgba32(d[i], d[i], d[i], 255);
                break;
            default:
                throw new NotSupportedException($"pixel format {c.PixelFormat}");
        }
        return Image.LoadPixelData<Rgba32>(px, c.Width, c.Height);
    }

    /// Texture parameters of a material instance, inherited through its parents (child values win).
    /// Scalar parameters of a material instance, inherited through its parents (child values win).
    public static Dictionary<string, float> ScalarParams(DefaultFileProvider provider, string materialPath)
    {
        var result = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        var pkg = Game.PackagePath(materialPath);
        UMaterialInterface? mat = null;
        try { mat = provider.LoadPackageObject<UMaterialInterface>(pkg + "." + Path.GetFileName(pkg)); } catch { }
        for (int depth = 0; mat is UMaterialInstance mi && depth < 8; depth++)
        {
            foreach (var p in mi.GetOrDefault<FScalarParameterValue[]>("ScalarParameterValues", []))
                if ((p.ParameterInfo?.Name.Text ?? p.Name) is { Length: > 0 } name && !result.ContainsKey(name)) result[name] = p.ParameterValue;
            mat = mi.Parent?.Load<UMaterialInterface>();
        }
        return result;
    }

    public static Dictionary<string, string> TextureParams(DefaultFileProvider provider, string materialPath)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pkg = Game.PackagePath(materialPath);
        UMaterialInterface? mat = null;
        try { mat = provider.LoadPackageObject<UMaterialInterface>(pkg + "." + Path.GetFileName(pkg)); } catch { }
        for (int depth = 0; mat != null && depth < 8; depth++)
        {
            if (mat is UMaterialInstance mi)
            {
                foreach (var p in mi.GetOrDefault<FTextureParameterValue[]>("TextureParameterValues", []))
                {
                    var name = p.ParameterInfo?.Name.Text ?? p.Name;
                    var tex = p.ParameterValue?.ResolvedObject?.GetPathName();
                    // An override set to None does not inherit the parent instance's texture: Unreal then uses
                    // the base material's own default. Record it as "" so parents can't fill it in.
                    if (!string.IsNullOrEmpty(name) && !result.ContainsKey(name)) result[name] = tex ?? "";
                }
                mat = mi.Parent?.Load<UMaterialInterface>();
            }
            else break;
        }
        return result;
    }

    /// Picks diffuse / normal / alpha / root / orm (AO, roughness, metal) textures out of a material's parameters by name.
    public static Dictionary<string, string> Classify(Dictionary<string, string> p)
    {
        var r = new Dictionary<string, string>();
        foreach (var (name, tex) in p)
        {
            if (tex.Length == 0) continue;   // overridden with None
            var n = name.ToLowerInvariant().Replace(" ", "").Replace("_", "");
            if (n.Contains("blood") || n.Contains("micro") || n.Contains("tattoo") || n.Contains("makeup")) continue;
            string? role =
                n.Contains("normal") ? "normal" :
                n.Contains("alpha") || n.Contains("opacity") ? "alpha" :
                n == "root" ? "root" :
                n == "aorm" ? "orm" :
                n.Contains("diffuse") || n.Contains("basecolor") || n.Contains("albedo") || n == "bc" || n.Contains("colormap") ? "diffuse" : null;
            if (role != null && !r.ContainsKey(role)) r[role] = tex;
        }
        return r;
    }
}
