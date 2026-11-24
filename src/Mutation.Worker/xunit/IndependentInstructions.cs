using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;

namespace Mutation.Worker;

/// <summary>状態を持たない整数演算と既知の比較だけを許す IL の照合</summary>
internal static class IndependentInstructions
{
    /// <summary>テストの発見と比較の意味を確認した xUnit 2.9.3 の成果物</summary>
    internal static bool KnownFramework(string directory) =>
        Matches(directory, "xunit.assert.dll", "BCD9711B22D227AC8CD4C1568E72433A0F576D2EC8AAE64AC508081892015B1D")
        && Matches(directory, "xunit.core.dll", "2F7FEEEC8C6DEC7DF684C25FB80AADB292B963D09723460F03D53C5AD2088ACC")
        && Matches(directory, "xunit.execution.dotnet.dll", "E70FEBE547C15F8155DB3E2D95C3BA4445A59CBC21A3E7541AB22ED49D3DCF7B");

    private static bool Matches(string directory, string name, string digest)
    {
        using var input = File.OpenRead(Path.Combine(directory, name));
        return Convert.ToHexString(SHA256.HashData(input)) == digest;
    }

    /// <summary>共有状態へのアクセスなしに終了可能な命令列の識別</summary>
    /// <param name="method">照合するメソッド本体</param>
    /// <param name="target">変異を載せた assembly</param>
    /// <param name="tests">テスト assembly</param>
    /// <returns>未知の命令や呼出し先のない本体であることの確認結果</returns>
    internal static bool Accepts(MethodBase method, Assembly target, Assembly tests)
    {
        if (!PlainSignature(method)) return false;
        if (method.GetMethodBody() is not { ExceptionHandlingClauses.Count: 0 } body || body.GetILAsByteArray() is not { } code) return false;
        if (body.LocalVariables.Any(local => !Scalar(local.LocalType)) || (!body.InitLocals && body.LocalVariables.Count != 0)) return false;
        var bytes = code.AsSpan();
        if (method.IsConstructor) return PlainConstructor(method, bytes);
        if (method == method.Module.Assembly.EntryPoint) return bytes is [.., 0x2a] && !bytes[..^1].ContainsAnyExcept((byte)0);
        return ClosedBody(method, target, tests, bytes);
    }

    private static bool ClosedBody(MethodBase method, Assembly target, Assembly tests, Span<byte> bytes)
    {
        var hasNew = false;
        var hasBranch = false;
        while (!bytes.IsEmpty)
        {
            var op = bytes[0];
            bytes = bytes[1..];
            if (!method.IsStatic && (op == 0x02 || (op == 0x0e && !bytes.IsEmpty && bytes[0] == 0))) return false;
            hasNew |= op == 0x73;
            hasBranch |= op is >= 0x2b and <= 0x44;
            if (!(op switch {
                0x73 => ConsumeReceiver(method, target, ref bytes),
                0x28 => ConsumeCall(method, target, tests, ref bytes),
                _ => Consume(op, ref bytes),
            })) return false;
        }
        return !(hasNew && hasBranch);
    }

    private static bool ConsumeCall(MethodBase method, Assembly target, Assembly tests, ref Span<byte> bytes)
    {
        if (bytes.Length < 4) return false;
        var callee = method.Module.ResolveMethod(BinaryPrimitives.ReadInt32LittleEndian(bytes));
        bytes = bytes[4..];
        return callee is not null && KnownCall(method, callee, target, tests);
    }

    // 新規オブジェクトは直後の非仮想呼び出しの receiver としてだけ使う。参照の比較や保存は認めない。
    private static bool ConsumeReceiver(MethodBase caller, Assembly target, ref Span<byte> bytes)
    {
        if (bytes.Length < 4 || caller.Module.ResolveMethod(BinaryPrimitives.ReadInt32LittleEndian(bytes)) is not ConstructorInfo ctor
            || ctor.DeclaringType?.Assembly != target || ctor.GetParameters().Length != 0) return false;
        bytes = bytes[4..];
        var arguments = 0;
        while (!bytes.IsEmpty && bytes[0] is >= 0x15 and <= 0x21)
        {
            var op = bytes[0];
            bytes = bytes[1..];
            if (!Consume(op, ref bytes)) return false;
            arguments++;
        }
        if (bytes.Length < 5 || bytes[0] is not (0x28 or 0x6f)) return false;
        var called = caller.Module.ResolveMethod(BinaryPrimitives.ReadInt32LittleEndian(bytes[1..]));
        bytes = bytes[5..];
        return called is MethodInfo { IsStatic: false, IsVirtual: false, IsGenericMethod: false }
            && called.DeclaringType == ctor.DeclaringType && called.GetParameters().Length == arguments;
    }

    private static bool Scalar(Type type) => type == typeof(int) || type == typeof(long) || type == typeof(bool) || type == typeof(uint) || type == typeof(ulong);

    private static bool PlainSignature(MethodBase method) =>
        (method.MethodImplementationFlags & MethodImplAttributes.Synchronized) == 0 &&
        (method is not MethodInfo m || m.ReturnType == typeof(void) || Scalar(m.ReturnType)) &&
        (method.GetParameters().All(p => Scalar(p.ParameterType)) || method == method.Module.Assembly.EntryPoint);

    private static bool PlainConstructor(MethodBase method, ReadOnlySpan<byte> code)
    {
        if (code.Length < 7 || code[0] != 0x02 || code[1] != 0x28 || code[^1] != 0x2a) return false;
        var baseCall = method.Module.ResolveMethod(BinaryPrimitives.ReadInt32LittleEndian(code[2..]));
        return baseCall is { IsConstructor: true, DeclaringType: { } parent } && parent == typeof(object)
            && baseCall.GetParameters().Length == 0 && !code[6..^1].ContainsAnyExcept((byte)0);
    }

    private static bool Consume(byte op, ref Span<byte> bytes)
    {
        // フィールドアクセスや間接呼出しを含まない ECMA-335 Partition III の命令だけを許可
        var size = OperandSize(op, bytes);
        if (size < 0 || size > bytes.Length) return false;
        bytes = bytes[size..];
        return true;
    }

    private static int OperandSize(byte op, Span<byte> bytes) => op switch
        {
            0x00 or >= 0x02 and <= 0x0d or >= 0x15 and <= 0x1e or 0x25 or 0x26 or 0x2a
                or >= 0x58 and <= 0x66 or >= 0xd6 and <= 0xdb => 0,
            0x0e or 0x10 or 0x11 or 0x13 or 0x1f => 1,
            0x20 => 4,
            0x21 => 8,
            >= 0x2b and <= 0x37 when bytes.Length >= 1 && bytes[0] < 128 => 1,
            >= 0x38 and <= 0x44 when bytes.Length >= 4 && BinaryPrimitives.ReadInt32LittleEndian(bytes) >= 0 => 4,
            0xfe when bytes.Length >= 1 && bytes[0] is >= 1 and <= 5 => 1,
            _ => -1,
        };

    private static bool KnownCall(MethodBase caller, MethodBase callee, Assembly target, Assembly tests)
    {
        var type = callee.DeclaringType;
        if (!callee.IsStatic) return false;
        if (type?.Assembly == target && type.FullName == "MutationInjected.MutantSwitch")
            return caller.Module.Assembly == target && callee.Name == "IsActive";
        if (type?.Assembly == target || type?.Assembly == tests) return !callee.IsVirtual && !callee.IsGenericMethod;
        if (type?.FullName != "Xunit.Assert" || type.Assembly.GetName().Name != "xunit.assert" || !callee.IsStatic) return false;
        var args = callee.GetParameters();
        return callee.Name == "Equal" && args.Length == 2 && args.All(p => p.ParameterType == typeof(int));
    }
}
