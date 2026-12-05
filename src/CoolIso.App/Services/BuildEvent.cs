using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CoolIso.App.Services;

/// <summary>
/// 脚本 → UI 的结构化事件。
///
/// 约定：脚本向 stdout 写一行 <c>##COOLISO##{json}</c>，其余行一律视为日志文本。
/// 这样同一个脚本既能被控制台直接使用，也能被 UI 精确驱动。
/// </summary>
public sealed class BuildEvent
{
    public const string Marker = "##COOLISO##";

    /// <summary>stage | progress | log | disc | check | done | error</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    /// <summary>阶段 id（stage/disc 用）</summary>
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    /// <summary>阶段或产物状态：pending | running | done | failed</summary>
    [JsonPropertyName("status")]
    public string? Status { get; set; }

    /// <summary>整体或阶段进度 0-100</summary>
    [JsonPropertyName("percent")]
    public double? Percent { get; set; }

    /// <summary>附加说明文本</summary>
    [JsonPropertyName("text")]
    public string? Text { get; set; }

    /// <summary>产物序号（disc 用，1 起）</summary>
    [JsonPropertyName("index")]
    public int? Index { get; set; }

    /// <summary>产物文件名</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>产物字节数</summary>
    [JsonPropertyName("size")]
    public long? Size { get; set; }

    /// <summary>错误码，例如 0x80070070</summary>
    [JsonPropertyName("code")]
    public string? Code { get; set; }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    /// <summary>尝试把一行输出解析为事件；不是事件行则返回 null。</summary>
    public static BuildEvent? TryParse(string line)
    {
        if (line is null) return null;

        int at = line.IndexOf(Marker, StringComparison.Ordinal);
        if (at < 0) return null;

        string payload = line.Substring(at + Marker.Length).Trim();
        if (payload.Length == 0) return null;

        try
        {
            return JsonSerializer.Deserialize<BuildEvent>(payload, JsonOpts);
        }
        catch (JsonException)
        {
            // 事件行写坏了不能影响整个流程，降级成普通日志
            return null;
        }
    }

    /// <summary>把事件序列化回一行（供脚本侧复用同一套约定）。</summary>
    public string ToLine() => Marker + JsonSerializer.Serialize(this, JsonOpts);
}
