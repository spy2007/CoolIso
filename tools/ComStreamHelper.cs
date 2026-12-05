// ISO Splitter - Windows 镜像分卷分盘工具
// Copyright (c) 2026 ISO Splitter contributors
// SPDX-License-Identifier: MIT
//
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

/// <summary>
/// 把 COM 对象（IMAPI2 返回的 ImageStream，实为 IStream）完整写入磁盘文件。
///
/// 为什么需要这个类：
///   IMAPI2 的 ImageStream 只暴露 vtable 接口（IStream），不走 IDispatch，
///   所以 PowerShell 里 $obj.Read() 会报"不包含名为 Read 的方法"，
///   也无法直接强转成 ComTypes.IStream。必须用 QueryInterface 拿真实接口指针。
///
/// 用 C# 老语法编译（PowerShell 5.1 的 Add-Type 不支持 using var / 可空引用类型）。
/// </summary>
public static class ComStreamHelper
{
    public static long SaveToFile(object comObj, string path, Action<long> progress)
    {
        if (comObj == null) throw new ArgumentNullException("comObj");

        IntPtr pUnk = Marshal.GetIUnknownForObject(comObj);
        IntPtr pStream = IntPtr.Zero;

        try
        {
            Guid iid = typeof(IStream).GUID;
            // .NET Framework 的签名是 ref Guid，.NET 5+ 是 in Guid。
            // ref 传给 in 参数在语义上等价，但新编译器会报 CS9191 警告，
            // 而 Add-Type 把警告当错误（CI 里就是这样失败的）。
            // 这里用不带编号的 disable：旧编译器不认识 9191 这个编号，会再报一次错。
#pragma warning disable
            int hr = Marshal.QueryInterface(pUnk, ref iid, out pStream);
#pragma warning restore
            if (hr != 0) throw new COMException("QueryInterface(IStream) 失败", hr);

            IStream stream = (IStream)Marshal.GetObjectForIUnknown(pStream);
            try
            {
                return ReadToFile(stream, path, progress);
            }
            finally
            {
                Marshal.ReleaseComObject(stream);
            }
        }
        finally
        {
            if (pStream != IntPtr.Zero) Marshal.Release(pStream);
            Marshal.Release(pUnk);
        }
    }

    private static long ReadToFile(IStream stream, string path, Action<long> progress)
    {
        FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write,
                                       FileShare.None, 1048576);
        IntPtr read = IntPtr.Zero;
        try
        {
            read = Marshal.AllocHGlobal(4);
            byte[] buffer = new byte[1048576];
            long total = 0;
            long nextReport = 67108864L;   // 每 64 MiB 报一次进度

            while (true)
            {
                Marshal.WriteInt32(read, 0);
                stream.Read(buffer, buffer.Length, read);
                int n = Marshal.ReadInt32(read);
                if (n <= 0) break;

                fs.Write(buffer, 0, n);
                total += n;

                if (total >= nextReport)
                {
                    if (progress != null) progress(total);
                    nextReport += 67108864L;
                }
            }

            fs.Flush();
            return total;
        }
        finally
        {
            if (read != IntPtr.Zero) Marshal.FreeHGlobal(read);
            fs.Dispose();
        }
    }
}
