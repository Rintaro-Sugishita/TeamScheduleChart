using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace TeamScheduleChart.Core;

public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        IgnoreReadOnlyProperties = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        // System.Text.Json は既定値入りのリストに追記せず置き換えるので、曜日の既定値は残らない
        Converters = { new JsonStringEnumConverter() },
    };

    public string Path { get; } = path;

    /// <summary>設定を読む。壊れていたら退避して既定値で始め、warning に説明を入れる。</summary>
    public AppSettings Load(out string? warning)
    {
        warning = null;
        if (!File.Exists(Path)) return new AppSettings();

        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path), Options)
                ?? throw new JsonException("内容が空です。");
            settings.Teams = [.. settings.Teams.OrderBy(t => t.Order)];
            foreach (var team in settings.Teams)
            {
                team.Members = [.. team.Members.OrderBy(m => m.Order)];
            }
            return settings;
        }
        catch (JsonException)
        {
            var backup = Path + ".broken";
            File.Copy(Path, backup, overwrite: true);
            warning = $"設定ファイルを読めなかったため、初期設定で起動しました。元のファイル: {backup}";
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        for (var i = 0; i < settings.Teams.Count; i++)
        {
            settings.Teams[i].Order = i;
            for (var j = 0; j < settings.Teams[i].Members.Count; j++) settings.Teams[i].Members[j].Order = j;
        }

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        // 書き込み中に落ちても元の設定が残るよう、別名で書いてから置き換える
        var temp = Path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, Options));
        File.Move(temp, Path, overwrite: true);
    }
}
