using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace StudyPad;

public sealed class LibraryFolder
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class LibraryItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>源文件绝对路径。只保存路径引用，不移动、不复制、不改名源文件。</summary>
    public string Path { get; set; } = "";
    public string? FolderId { get; set; }
}

public sealed class LibraryData
{
    public List<LibraryFolder> Folders { get; set; } = new();
    public List<LibraryItem> Items { get; set; } = new();
}

/// <summary>资料库：虚拟文件夹 + 指向源文件路径的条目；数据存 %LocalAppData%\StudyPad。</summary>
public sealed class LibraryStore
{
    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string DataRoot { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StudyPad");
    private static string LibraryPath => Path.Combine(DataRoot, "library.json");
    private static string AnnotationDir => Path.Combine(DataRoot, "annotations");
    private static string WhiteboardPath => Path.Combine(DataRoot, "whiteboard.json");

    public LibraryData Data { get; private set; } = new();

    public LibraryStore()
    {
        Load();
    }

    public void Load()
    {
        try
        {
            if (File.Exists(LibraryPath))
                Data = JsonSerializer.Deserialize<LibraryData>(File.ReadAllText(LibraryPath), JsonOpts) ?? new LibraryData();
        }
        catch { Data = new LibraryData(); }
        Data.Folders ??= new();
        Data.Items ??= new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataRoot);
            File.WriteAllText(LibraryPath, JsonSerializer.Serialize(Data, JsonOpts));
        }
        catch { }
    }

    // ---------- 条目 ----------

    public LibraryItem AddItem(string path, string? folderId)
    {
        var item = new LibraryItem
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = Path.GetFileNameWithoutExtension(path),
            Path = path,
            FolderId = folderId,
        };
        Data.Items.Add(item);
        Save();
        return item;
    }

    public void RenameItem(string id, string name)
    {
        var it = Data.Items.FirstOrDefault(x => x.Id == id);
        if (it == null) return;
        it.Name = name;
        Save();
    }

    /// <summary>仅从资料库移除条目，不删除源文件。</summary>
    public void RemoveItem(string id)
    {
        Data.Items.RemoveAll(x => x.Id == id);
        Save();
    }

    public void MoveItem(string id, string? folderId)
    {
        var it = Data.Items.FirstOrDefault(x => x.Id == id);
        if (it == null) return;
        it.FolderId = folderId;
        Save();
    }

    // ---------- 文件夹 ----------

    public LibraryFolder AddFolder(string name)
    {
        var f = new LibraryFolder { Id = Guid.NewGuid().ToString("N"), Name = name };
        Data.Folders.Add(f);
        Save();
        return f;
    }

    public void RenameFolder(string id, string name)
    {
        var f = Data.Folders.FirstOrDefault(x => x.Id == id);
        if (f == null) return;
        f.Name = name;
        Save();
    }

    public void DeleteFolder(string id)
    {
        Data.Items.ForEach(x => { if (x.FolderId == id) x.FolderId = null; });
        Data.Folders.RemoveAll(x => x.Id == id);
        Save();
    }

    // ---------- 墨迹批注（旁挂，不改源文件） ----------

    public static string AnnotationPath(string sourcePath)
    {
        var norm = Path.GetFullPath(sourcePath).ToLowerInvariant();
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(norm)));
        return Path.Combine(AnnotationDir, hash + ".json");
    }

    /// <summary>
    /// 读批注：新格式 { "页": { "Strokes": [...], "Highlights": [...] } }；
    /// 兼容旧格式 { "页": [笔画...] }（旧文件没有高亮，自动按空高亮升级读取）。
    /// </summary>
    public static Dictionary<int, PageAnnotations> LoadAnnotations(string path)
    {
        try
        {
            if (!File.Exists(path)) return new();
            string json = File.ReadAllText(path);
            bool isNew = false;
            using (var doc = JsonDocument.Parse(json))
            {
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        isNew = prop.Value.ValueKind == JsonValueKind.Object;
                        break;
                    }
                }
            }
            if (isNew)
            {
                var n = JsonSerializer.Deserialize<Dictionary<int, PageAnnotations>>(json, JsonOpts);
                if (n == null) return new();
                foreach (var kv in n)
                {
                    kv.Value.Strokes ??= new();
                    kv.Value.Highlights ??= new();
                }
                return n;
            }
            var old = JsonSerializer.Deserialize<Dictionary<int, List<StrokeData>>>(json, JsonOpts) ?? new();
            var res = new Dictionary<int, PageAnnotations>();
            foreach (var kv in old)
                res[kv.Key] = new PageAnnotations { Strokes = kv.Value ?? new() };
            return res;
        }
        catch { }
        return new();
    }

    public static void SaveAnnotations(string path, Dictionary<int, PageAnnotations> data)
    {
        try
        {
            Directory.CreateDirectory(AnnotationDir);
            File.WriteAllText(path, JsonSerializer.Serialize(data, JsonOpts));
        }
        catch { }
    }

    // ---------- 阅读进度（记住每份文档上次看到第几页，0 基；旁挂，不改源文件） ----------

    private static string ProgressPath => Path.Combine(DataRoot, "progress.json");
    private static Dictionary<string, int>? _progress;

    private static string ProgressKey(string sourcePath) => Path.GetFullPath(sourcePath).ToLowerInvariant();

    private static Dictionary<string, int> ProgressMap()
    {
        if (_progress != null) return _progress;
        try
        {
            if (File.Exists(ProgressPath))
                _progress = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(ProgressPath), JsonOpts) ?? new();
        }
        catch { }
        return _progress ??= new();
    }

    /// <summary>该源文件上次看到的页（0 基）；没有记录返回 -1。</summary>
    public static int LoadProgress(string sourcePath)
    {
        try { return ProgressMap().TryGetValue(ProgressKey(sourcePath), out int p) ? p : -1; }
        catch { return -1; }
    }

    public static void SaveProgress(string sourcePath, int pageIndex)
    {
        if (pageIndex < 0) return;
        try
        {
            var map = ProgressMap();
            var key = ProgressKey(sourcePath);
            if (map.TryGetValue(key, out int old) && old == pageIndex) return;
            map[key] = pageIndex;
            Directory.CreateDirectory(DataRoot);
            File.WriteAllText(ProgressPath, JsonSerializer.Serialize(map, JsonOpts));
        }
        catch { }
    }

    public static void ClearProgress(string sourcePath)
    {
        try
        {
            var map = ProgressMap();
            if (!map.Remove(ProgressKey(sourcePath))) return;
            Directory.CreateDirectory(DataRoot);
            File.WriteAllText(ProgressPath, JsonSerializer.Serialize(map, JsonOpts));
        }
        catch { }
    }

    // ---------- 白板 ----------

    public static (List<StrokeData> Strokes, double OffX, double OffY, double Zoom) LoadWhiteboard()
    {
        try
        {
            if (File.Exists(WhiteboardPath))
            {
                var d = JsonSerializer.Deserialize<WhiteboardData>(File.ReadAllText(WhiteboardPath), JsonOpts);
                if (d != null) return (d.Strokes ?? new(), d.OffX, d.OffY, d.Zoom <= 0 ? 1 : d.Zoom);
            }
        }
        catch { }
        return (new List<StrokeData>(), 0, 0, 1);
    }

    public static void SaveWhiteboard(List<StrokeData> strokes, double offX, double offY, double zoom)
    {
        try
        {
            Directory.CreateDirectory(DataRoot);
            var d = new WhiteboardData { Strokes = new List<StrokeData>(strokes), OffX = offX, OffY = offY, Zoom = zoom };
            File.WriteAllText(WhiteboardPath, JsonSerializer.Serialize(d, JsonOpts));
        }
        catch { }
    }

    private sealed class WhiteboardData
    {
        public List<StrokeData>? Strokes { get; set; }
        public double OffX { get; set; }
        public double OffY { get; set; }
        public double Zoom { get; set; } = 1;
    }
}
