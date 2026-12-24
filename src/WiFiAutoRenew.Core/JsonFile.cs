using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WiFiAutoRenew.Core;

/// <summary>JSON 檔案的原子寫入與容錯讀取。</summary>
internal static class JsonFile
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static void Write<T>(string path, T value) =>
        WriteBytes(path, JsonSerializer.SerializeToUtf8Bytes(value, Options));

    public static void WriteBytes(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>檔案不存在或損毀時回傳 false；損毀的檔案會改名為 .bad 保留。</summary>
    public static bool TryRead<T>(string path, out T value, out bool corrupted) where T : class
    {
        value = null!;
        corrupted = false;
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Options);
            if (parsed is not null)
            {
                value = parsed;
                return true;
            }
        }
        catch (JsonException)
        {
        }

        corrupted = true;
        File.Move(path, path + ".bad", overwrite: true);
        return false;
    }
}
