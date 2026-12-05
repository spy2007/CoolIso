using System;
using System.IO;
using CoolIso.App.Services;

// 独立验证 IsoProbe：不启动 UI，直接对真实 ISO 跑探测。
//
// 用法:
//   dotnet run --project tools/ProbeTest -- <iso>           期望识别为 Windows 镜像
//   dotnet run --project tools/ProbeTest -- "!<iso>"        期望判定为非镜像
//
// 前缀 ! 表示「这个文件本来就该被拒绝」，用于回归已拆分产物、PE 镜像等。

int pass = 0, fail = 0;

foreach (var arg in args)
{
    bool expectInvalid = arg.StartsWith("!");
    string path = expectInvalid ? arg.Substring(1) : arg;

    Console.WriteLine($"=== {Path.GetFileName(path)}" + (expectInvalid ? "   [期望: 非镜像]" : ""));

    if (!File.Exists(path))
    {
        Console.WriteLine("    SKIP: 文件不存在");
        continue;
    }

    var sw = System.Diagnostics.Stopwatch.StartNew();
    var info = IsoProbe.Inspect(path);
    sw.Stop();

    Console.WriteLine($"    IsValid={info.IsValid}  IsUncertain={info.IsUncertain}  FS='{info.FileSystem}'  {sw.ElapsedMilliseconds}ms");
    Console.WriteLine($"    Label='{info.VolumeLabel}'  Wim={info.HasWim}  Esd={info.HasEsd}  {info.SizeText}");
    if (!string.IsNullOrEmpty(info.Error)) Console.WriteLine($"    Error: {info.Error}");

    bool ok;
    string verdict;

    if (expectInvalid)
    {
        // 期望被拒绝：必须给出明确否定，不能是「不确定」
        ok = !info.IsValid && !info.IsUncertain;
        verdict = ok ? "PASS（正确拒绝）" : "FAIL（应明确拒绝，实际未拒绝）";
    }
    else
    {
        ok = info.IsValid;
        verdict = ok ? "PASS（识别为 Windows 镜像）"
                     : info.IsUncertain ? "FAIL（不确定，应能识别）"
                                        : "FAIL（误判为非镜像）";
    }

    Console.WriteLine($"    → {verdict}");
    if (ok) pass++; else fail++;
}

Console.WriteLine();
Console.WriteLine($"通过 {pass}，失败 {fail}");
return fail == 0 ? 0 : 1;
