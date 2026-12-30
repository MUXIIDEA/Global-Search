using System.Runtime.InteropServices;
using System.Text;

namespace FocusSearch.App.Interop;

/// <summary>
/// 运行时编译 HLSL。本机没有 fxc.exe，但系统自带 d3dcompiler_47.dll，
/// 所以着色器以源码形式随程序分发、启动时编译。
/// </summary>
internal static class HlslCompiler
{
    // ID3DBlob 与 ID3D10Blob 同 IID
    private static readonly Guid IID_ID3DBlob = new("8BA5FB08-5195-40E2-AC58-0D989C3A0102");

    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern int D3DCompile(
        IntPtr pSrcData,
        int srcDataSize,
        [MarshalAs(UnmanagedType.LPStr)] string? pSourceName,
        IntPtr pDefines,
        IntPtr pInclude,
        [MarshalAs(UnmanagedType.LPStr)] string pEntrypoint,
        [MarshalAs(UnmanagedType.LPStr)] string pTarget,
        uint flags1,
        uint flags2,
        out IntPtr ppCode,
        out IntPtr ppErrorMsgs);

    private const uint D3DCOMPILE_OPTIMIZATION_LEVEL3 = 0x200;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryInterfaceDelegate(IntPtr self, ref Guid iid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseDelegate(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr GetBufferPointerDelegate(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetBufferSizeDelegate(IntPtr self);

    /// <summary>
    /// 编译像素着色器，返回字节码；失败时 error 带编译器报错。
    /// 这里手动走 vtable 而不是用 ComImport 接口：ComImport 在 out 参数上的封送
    /// 在本机会拿到空指针，读不出字节码（探测阶段实测）。
    /// </summary>
    internal static bool TryCompile(string hlsl, out byte[]? bytecode, out string? error)
    {
        bytecode = null;
        error = null;

        var bytes = Encoding.ASCII.GetBytes(hlsl);
        var src = Marshal.AllocHGlobal(bytes.Length);

        try
        {
            Marshal.Copy(bytes, 0, src, bytes.Length);

            // WPF 的 ShaderEffect 只吃 ps_2_0：ps_3_0 能编译通过，但渲染输出全零。
            var hr = D3DCompile(src, bytes.Length, "liquid-glass.hlsl", IntPtr.Zero, IntPtr.Zero,
                "main", "ps_2_0", D3DCOMPILE_OPTIMIZATION_LEVEL3, 0,
                out var codePtr, out var errPtr);

            if (hr != 0 || codePtr == IntPtr.Zero)
            {
                error = errPtr == IntPtr.Zero
                    ? $"D3DCompile 失败 hr=0x{hr:X8}"
                    : $"hr=0x{hr:X8} {ReadBlob(errPtr)}";
                Release(errPtr);
                Release(codePtr);
                return false;
            }

            var blob = QueryInterfaceBlob(codePtr);
            var size = InvokeGetBufferSize(blob);
            var ptr = InvokeGetBufferPointer(blob);

            if (size <= 0 || ptr == IntPtr.Zero)
            {
                error = $"字节码为空（size={size} ptr=0x{ptr.ToInt64():X}）";
                Release(blob);
                Release(codePtr);
                return false;
            }

            bytecode = new byte[size];
            Marshal.Copy(ptr, bytecode, 0, size);

            Release(blob);
            Release(codePtr);
            return true;
        }
        catch (Exception ex)
        {
            error = $"编译异常：{ex.Message}";
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(src);
        }
    }

    private static IntPtr QueryInterfaceBlob(IntPtr unknown)
    {
        var vtbl = Marshal.ReadIntPtr(unknown);
        var qi = Marshal.GetDelegateForFunctionPointer<QueryInterfaceDelegate>(
            Marshal.ReadIntPtr(vtbl, 0));

        var iid = IID_ID3DBlob;
        if (qi(unknown, ref iid, out var ppv) == 0 && ppv != IntPtr.Zero)
        {
            // QI 自带 AddRef，原指针仍要释放
            Release(unknown);
            return ppv;
        }

        return unknown;
    }

    private static int InvokeGetBufferSize(IntPtr blob)
    {
        var vtbl = Marshal.ReadIntPtr(blob);
        var fn = Marshal.GetDelegateForFunctionPointer<GetBufferSizeDelegate>(
            Marshal.ReadIntPtr(vtbl, 4 * IntPtr.Size));
        return fn(blob);
    }

    private static IntPtr InvokeGetBufferPointer(IntPtr blob)
    {
        var vtbl = Marshal.ReadIntPtr(blob);
        var fn = Marshal.GetDelegateForFunctionPointer<GetBufferPointerDelegate>(
            Marshal.ReadIntPtr(vtbl, 3 * IntPtr.Size));
        return fn(blob);
    }

    private static void Release(IntPtr obj)
    {
        if (obj == IntPtr.Zero) return;
        var vtbl = Marshal.ReadIntPtr(obj);
        var fn = Marshal.GetDelegateForFunctionPointer<ReleaseDelegate>(
            Marshal.ReadIntPtr(vtbl, 2 * IntPtr.Size));
        fn(obj);
    }

    private static string ReadBlob(IntPtr blob)
    {
        try
        {
            var size = InvokeGetBufferSize(blob);
            var ptr = InvokeGetBufferPointer(blob);
            if (size <= 0 || ptr == IntPtr.Zero) return "(空错误信息)";

            var buf = new byte[size];
            Marshal.Copy(ptr, buf, 0, size);
            return Encoding.ASCII.GetString(buf).TrimEnd('\0');
        }
        catch (Exception ex)
        {
            return $"(读取错误信息失败：{ex.Message})";
        }
    }
}
