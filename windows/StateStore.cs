using System.IO;
using System.Text.Json;

namespace Clothesline;

internal static class StateStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static IReadOnlyList<string> Read()
    {
        try
        {
            var state = JsonSerializer.Deserialize<StateFile>(File.ReadAllText(AppPaths.StateFile));
            if (state?.Paths == null || state.Paths.Any(string.IsNullOrWhiteSpace))
                throw new JsonException("绳上路径记录无效");
            return state.Paths;
        }
        catch (FileNotFoundException) { return Array.Empty<string>(); }
        catch (DirectoryNotFoundException) { return Array.Empty<string>(); }
    }

    public static bool Save(IEnumerable<string> paths)
    {
        try
        {
            var json = JsonSerializer.Serialize(new StateFile { Paths = paths.ToList() }, Json);
            AtomicFile.WriteText(AppPaths.StateFile, json);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("写入 state.json 失败: " + ex.Message);
            return false;
        }
    }

    private sealed class StateFile
    {
        public List<string>? Paths { get; set; }
    }
}
