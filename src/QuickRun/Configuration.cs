using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace QuickRun;

internal sealed partial class Configuration(string folder)
{
    private sealed record Document(TaskDefinition[] Tasks);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public string FilePath { get; } = Path.Combine(folder, "config.json");
    public IReadOnlyList<TaskDefinition> Tasks { get; private set; } = [];

    public TaskDefinition? Find(string id) =>
        Tasks.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public void Reload()
    {
        Directory.CreateDirectory(folder);
        if (!File.Exists(FilePath))
        {
            using var stream = new FileStream(FilePath, FileMode.CreateNew, FileAccess.Write);
            stream.Write("{\n  \"tasks\": []\n}\n"u8);
        }
        try
        {
            var definitions = JsonSerializer.Deserialize<Document>(File.ReadAllText(FilePath, Encoding.UTF8), Options)
                ?.Tasks ?? throw new InvalidDataException("缺少 tasks 数组。");
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < definitions.Length; i++)
            {
                var task = definitions[i];
                string? problem = Validate(task);
                if (problem != null) throw new InvalidDataException($"第 {i + 1} 个任务：{problem}");
                if (!ids.Add(task.Id)) throw new InvalidDataException($"任务短名重复：{task.Id}");
            }
            Tasks = definitions;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"配置格式错误，第 {ex.LineNumber + 1} 行，第 {ex.BytePositionInLine + 1} 字节，字段 {ex.Path}。", ex);
        }
    }

    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ShortName();

    private static string? Validate(TaskDefinition? task)
    {
        if (task == null || !ShortName().IsMatch(task.Id ?? ""))
            return "id 应为 1～64 位，以英文字母或数字开头，另允许 . _ -。";
        if (string.IsNullOrWhiteSpace(task.Name) || task.Group == null) return "name 不能为空，group 应为文本。";
        if (string.IsNullOrWhiteSpace(task.Command) || task.Command.Contains('\0')) return "command 应为有效命令。";
        if (string.IsNullOrWhiteSpace(task.Cwd) || !Path.IsPathFullyQualified(task.Cwd) ||
            task.Cwd.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return "cwd 需要绝对路径。";
        if (task.Mode is not ("once" or "service")) return "mode 只能为 once 或 service。";
        if (task.Shell is not ("pwsh" or "cmd")) return "shell 只能为 pwsh 或 cmd。";
        if (task.Encoding is not (null or "utf-8")) return "encoding 可省略或指定 utf-8。";
        if (task.KeepAliveOnExit && !task.IsService) return "keepAliveOnExit 仅用于 service 任务。";
        if (task.Interactive && task.IsService) return "独立交互控制台仅用于 once 任务。";
        return null;
    }
}
