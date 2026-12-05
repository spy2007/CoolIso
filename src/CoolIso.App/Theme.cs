using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace CoolIso.App;

/// <summary>
/// 主题资源解析。
///
/// 数据模型里的状态色（勾=绿 / 转圈=强调 / 叉=红 / 等待=灰）需要在 DataTemplate 里
/// 以 Brush 绑定，而 x:Bind 不支持 ThemeResource，所以这里按当前主题把令牌取出来。
///
/// 注意：令牌放在 Themes/Tokens.xaml 的 ThemeDictionaries 里，而 Tokens.xaml 本身
/// 是 App.Resources 的一个 **合并** 字典。WinUI 不会把合并字典里的 ThemeDictionaries
/// 提升到 Application.Resources.ThemeDictionaries，所以必须递归查找——
/// 否则会静默落到 fallback 颜色（浅色值），在深色主题下变成「深底深字」看不见。
/// </summary>
public static class Theme
{
    public static Brush Resolve(string key, string fallbackHex)
    {
        var app = Application.Current;
        if (app?.Resources is { } res)
        {
            string themeKey = app.RequestedTheme == ApplicationTheme.Dark ? "Dark" : "Light";
            var found = Find(res, key, themeKey);
            if (found is not null) return found;
        }

        return FromHex(fallbackHex);
    }

    private static Brush? Find(ResourceDictionary dict, string key, string themeKey)
    {
        // 1) 字典自身
        if (dict.TryGetValue(key, out object? direct) && direct is Brush db) return db;

        // 2) 它的 ThemeDictionaries 中当前主题那一份
        var themes = dict.ThemeDictionaries;
        if (themes is not null
            && themes.TryGetValue(themeKey, out object? themeObj)
            && themeObj is ResourceDictionary themeDict)
        {
            if (themeDict.TryGetValue(key, out object? themed) && themed is Brush tb) return tb;
            var nested = Find(themeDict, key, themeKey);
            if (nested is not null) return nested;
        }

        // 3) 递归合并字典
        var merged = dict.MergedDictionaries;
        if (merged is not null)
        {
            foreach (var child in merged)
            {
                var r = Find(child, key, themeKey);
                if (r is not null) return r;
            }
        }

        return null;
    }

    public static SolidColorBrush FromHex(string hex)
    {
        string h = hex.TrimStart('#');
        byte a = 255, r, g, b;

        if (h.Length == 8)
        {
            a = Convert.ToByte(h.Substring(0, 2), 16);
            r = Convert.ToByte(h.Substring(2, 2), 16);
            g = Convert.ToByte(h.Substring(4, 2), 16);
            b = Convert.ToByte(h.Substring(6, 2), 16);
        }
        else
        {
            r = Convert.ToByte(h.Substring(0, 2), 16);
            g = Convert.ToByte(h.Substring(2, 2), 16);
            b = Convert.ToByte(h.Substring(4, 2), 16);
        }

        return new SolidColorBrush(Color.FromArgb(a, r, g, b));
    }

    public static Brush Success => Resolve("C_Success", "#0F7B0F");
    public static Brush Danger => Resolve("C_Danger", "#C42B1C");
    public static Brush Accent => Resolve("C_Accent", "#005FB8");
    public static Brush Warning => Resolve("C_Warning", "#9D5D00");
    public static Brush Secondary => Resolve("C_TextSecondary", "#9E000000");
    public static Brush Tertiary => Resolve("C_TextTertiary", "#72000000");
}
