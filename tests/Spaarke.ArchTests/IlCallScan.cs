using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;

namespace Spaarke.ArchTests;

/// <summary>
/// The COMPILED counterpart of <see cref="SourceScan"/>: which methods a type's IL actually references, and which
/// string constants it loads.
/// </summary>
/// <remarks>
/// <para><b>Why IL, not text.</b> A text scan answers "does this file mention a call shaped like X"; it cannot know a
/// receiver's TYPE. <c>sp.GetRequiredService&lt;DataverseWebApiService&gt;().RevokeAccessAsync(…)</c> and a parameter of
/// the concrete client that happens to share a name with a seam field are both invisible to it (task 132 verifier seeds
/// S5 and S6). The compiler has already resolved every call to a method token, so reading those tokens answers the
/// question exactly, whatever the receiver expression, lambda, local function, async state machine or method-group
/// conversion wraps it. Likewise a string the compiler folded from constant pieces (<c>"Grant" + "Access"</c>), a
/// <c>nameof</c> and a <c>const</c> are all one <c>ldstr</c> by the time they reach IL.</para>
///
/// <para><b>What counts as a method reference</b>: every instruction whose operand is a method token —
/// <c>call</c>, <c>callvirt</c>, <c>newobj</c>, <c>ldftn</c>, <c>ldvirtftn</c>, <c>jmp</c> — and an <c>ldtoken</c> of a
/// method (the handle an expression tree or <c>MethodBase.GetMethodFromHandle</c> is built from). <b>A string load</b>
/// is an <c>ldstr</c>. Compiler-generated types (closures, state machines) are attributed to their OUTERMOST declaring
/// type, which is the type a reviewer reads; <see cref="SourceMethodName"/> maps an async / iterator state machine back
/// to the method it was compiled from.</para>
///
/// <para><b>Fails loud.</b> An IL stream that cannot be decoded, or a token that cannot be resolved, throws — a scanner
/// that skipped what it could not read would under-report silently, which for a guard is worse than none.</para>
///
/// <para><b>Not a method reference</b>: a <c>dynamic</c> call — its member name is a binder STRING, which
/// <see cref="StringLoads"/> does see. <b>Not visible to a reference scan</b>: a method chosen at RUN time — found by
/// reflection (by a name, a signature, a position or a metadata token), bound by a late binder, reached through an
/// <c>[UnsafeAccessor]</c> extern declared on the caller's own type, or run from code the scan cannot read (emitted IL, an
/// assembly loaded at run time). The POA guard bans a LIST of such APIs through this scan's references (C7) and the
/// <c>[UnsafeAccessor]</c> attribute through the assemblies' metadata (C8) — not every way to choose a method at run time
/// (task 132, owner rounds 48 / 55 / 56). That is why the share-write eviction does not depend on this scan: since round 55
/// it is made by the client's own share writes, however they are called. An action URL assembled from variables at run
/// time is beyond any static scan.</para>
///
/// <para><b>The ONE IL reader</b> (batch-4 integration, owner round 56 class b: no duplicate mechanism). Task 167's compiled
/// rule (<c>NoServerCodeWritesTheHostEnvironmentName</c>) reads assemblies that are NOT loaded, for example the L2 control
/// plane, built to its own <c>bin/</c>. <see cref="FileUses"/> serves it. It uses the same decoder (<see cref="Instructions(byte[], Func{string})"/>)
/// over the method bodies <see cref="System.Reflection.Metadata"/> reads from the file, and it resolves each method token
/// against that file's metadata instead of a loaded module. Nothing is loaded and nothing runs. It replaces task 167's
/// separate <c>CompiledIl</c> reader.</para>
/// </remarks>
internal static class IlCallScan
{
    private static readonly OpCode[] OneByte = new OpCode[0x100];
    private static readonly OpCode[] TwoByte = new OpCode[0x100];

    static IlCallScan()
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode op)
            {
                continue;
            }

            var value = unchecked((ushort)op.Value);
            if (op.Size == 1)
            {
                OneByte[value] = op;
            }
            else
            {
                TwoByte[value & 0xFF] = op;
            }
        }
    }

    private const BindingFlags Declared =
        BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    /// <summary>Metadata tables an <c>ldtoken</c> operand can name a METHOD from (MethodDef, MemberRef, MethodSpec).</summary>
    private const int MethodDefTable = 0x06;
    private const int MemberRefTable = 0x0A;
    private const int MethodSpecTable = 0x2B;

    /// <summary>The outermost declaring type — what a closure or state machine is attributed to.</summary>
    internal static Type Outermost(Type type)
    {
        while (type.DeclaringType is not null)
        {
            type = type.DeclaringType;
        }

        return type;
    }

    /// <summary>A type and every type nested in it, at any depth (closures and state machines included).</summary>
    internal static IEnumerable<Type> WithNested(Type type) =>
        new[] { type }.Concat(type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).SelectMany(WithNested));

    /// <summary>
    /// The source-level method a compiled body belongs to: the method itself for a body of the outermost type; for an
    /// async / iterator state machine, the method the compiler built it from (its <see cref="StateMachineAttribute"/>);
    /// for any other compiler-generated body (a lambda's closure), <c>"{nested type}.{method}"</c> — never one of the
    /// outermost type's method names, so a pin on method names cannot be satisfied by a lambda by accident.
    /// </summary>
    internal static string SourceMethodName(Type caller, MethodBase callerMethod) =>
        SourceMethod(caller, callerMethod)?.Name ?? $"{caller.Name}.{callerMethod.Name}";

    /// <summary>
    /// The outermost type's own method a compiled body belongs to — the method itself, or the method an async / iterator
    /// state machine was built from — or <c>null</c> for any other compiler-generated body (a lambda's closure). A pin
    /// that compares these by METADATA identity (<see cref="MemberInfo.HasSameMetadataDefinitionAs"/>) cannot be
    /// satisfied by an overload that shares a pinned method's name (task 132 verifier seed N2).
    /// </summary>
    /// <remarks>
    /// The answer for a compiler-generated type depends on that type alone, so it is computed once per type and kept
    /// for the life of the test process (<see cref="NestedOwners"/>). Before this cache, every IL reference made from a
    /// closure or state machine re-read <see cref="StateMachineAttribute"/> off every method of the outermost type, and
    /// that lookup was most of the arch suite's run time (bff-test-host-sharing-r1 design §13, R1).
    /// <c>IlCallScanSourceMethodCacheTests</c> pins the cached answer to the uncached one for every nested type the IL guards scan.
    /// </remarks>
    internal static MethodBase? SourceMethod(Type caller, MethodBase callerMethod)
    {
        var outermost = Outermost(caller);
        if (caller == outermost)
        {
            return callerMethod;
        }

        return NestedOwners.GetOrAdd(caller, NestedOwner);
    }

    /// <summary>
    /// The per-process cache behind <see cref="SourceMethod"/>, keyed by the calling nested type exactly as passed (a
    /// definition or a constructed generic type). It lives in this test process's memory only: nothing on disk, nothing
    /// shared between processes or sessions.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, MethodBase?> NestedOwners = new();

    /// <summary>
    /// The outermost type's own method that the compiler-generated type <paramref name="caller"/> was built from — the
    /// method whose <see cref="StateMachineAttribute"/> names its definition — or <c>null</c> (a lambda's closure, or a
    /// state machine of a method declared on a nested type). The lookup <see cref="SourceMethod"/> always did; only the
    /// caching is new.
    /// </summary>
    private static MethodBase? NestedOwner(Type caller)
    {
        var outermost = Outermost(caller);
        var stateMachine = caller.IsGenericType ? caller.GetGenericTypeDefinition() : caller;
        var owner = WithNested(outermost)
            .SelectMany(t => t.GetMethods(Declared))
            .FirstOrDefault(m => m.GetCustomAttribute<StateMachineAttribute>()?.StateMachineType == stateMachine);

        return owner is not null && owner.DeclaringType == outermost ? owner : null;
    }

    /// <summary>
    /// The compiled body that runs a method's source: the <c>MoveNext</c> of its async / iterator state machine, or the
    /// method's own body when it has none.
    /// </summary>
    internal static MethodBase CompiledBody(MethodInfo method)
    {
        var stateMachine = method.GetCustomAttribute<StateMachineAttribute>()?.StateMachineType;
        return stateMachine is null
            ? method
            : stateMachine.GetMethod("MoveNext", Declared)
              ?? throw new InvalidOperationException($"{Describe(method)}'s state machine {stateMachine.Name} has no MoveNext.");
    }

    /// <summary>
    /// Every method referenced from <paramref name="types"/>' own method and constructor bodies, as
    /// (the calling type, the calling method, the referenced method).
    /// </summary>
    internal static IEnumerable<(Type Caller, MethodBase CallerMethod, MethodBase Target)> MethodReferences(IEnumerable<Type> types)
    {
        foreach (var type in types)
        {
            foreach (var method in Bodies(type))
            {
                foreach (var target in ReferencedMethods(method))
                {
                    yield return (type, method, target);
                }
            }
        }
    }

    /// <summary>Every method referenced from ONE body (same rules as <see cref="MethodReferences"/>), in IL order.</summary>
    internal static IEnumerable<MethodBase> ReferencedMethods(MethodBase method)
    {
        foreach (var operand in TokenOperands(method))
        {
            var target = operand.Kind switch
            {
                OperandType.InlineMethod => Resolve(method, operand.Token, (module, token, ta, ma) => module.ResolveMethod(token, ta, ma)),
                OperandType.InlineTok when IsMethodTable(operand.Token) =>
                    Resolve(method, operand.Token, (module, token, ta, ma) => module.ResolveMember(token, ta, ma)) as MethodBase,
                _ => null,
            };

            if (target is not null)
            {
                yield return target;
            }
        }
    }

    /// <summary>
    /// Every TYPE referenced as an IL operand from <paramref name="types"/>' own method and constructor bodies: the
    /// type-token operands (<c>castclass</c>, <c>isinst</c>, <c>box</c>, <c>unbox</c>, <c>newarr</c>, <c>initobj</c>,
    /// <c>ldobj</c>, <c>stobj</c>, <c>constrained.</c>, <c>sizeof</c>, …) and an <c>ldtoken</c> of a type (the handle a
    /// <c>typeof</c> is built from). Task 188 round 4b: a <c>typeof(Seam)</c> or a cast to a seam references the seam even
    /// when no method of it is called (<c>((Delegate)sp.GetService(typeof(Seam))).DynamicInvoke(…)</c>). A
    /// <c>newobj</c>'s type is its constructor's declaring type, which <see cref="MethodReferences"/> already yields.
    /// </summary>
    internal static IEnumerable<(Type Caller, MethodBase CallerMethod, Type Target)> TypeReferences(IEnumerable<Type> types)
    {
        foreach (var type in types)
        {
            foreach (var method in Bodies(type))
            {
                foreach (var instruction in Instructions(method))
                {
                    var kind = instruction.OpCode.OperandType;
                    if (kind != OperandType.InlineType && !(kind == OperandType.InlineTok && IsTypeTable(instruction.Operand)))
                    {
                        continue;
                    }

                    var target = Resolve(method, instruction.Operand, (module, token, ta, ma) => module.ResolveType(token, ta, ma));
                    if (target is not null)
                    {
                        yield return (type, method, target);
                    }
                }
            }
        }
    }

    /// <summary>The methods and constructors (static ones included) a type declares: the bodies a scan reads.</summary>
    internal static IEnumerable<MethodBase> DeclaredBodies(Type type) => Bodies(type);

    /// <summary>Metadata tables a type-token operand names a TYPE from (TypeRef, TypeDef, TypeSpec).</summary>
    private static bool IsTypeTable(int token) => (token >> 24) is 0x01 or 0x02 or 0x1B;

    /// <summary>Every string constant (<c>ldstr</c>) loaded from <paramref name="types"/>' own method and constructor bodies.</summary>
    internal static IEnumerable<(Type Caller, MethodBase CallerMethod, string Value)> StringLoads(IEnumerable<Type> types)
    {
        foreach (var type in types)
        {
            foreach (var method in Bodies(type))
            {
                foreach (var operand in TokenOperands(method).Where(o => o.Kind == OperandType.InlineString))
                {
                    string value;
                    try
                    {
                        value = method.Module.ResolveString(operand.Token);
                    }
                    catch (ArgumentException ex)
                    {
                        throw new InvalidOperationException(
                            $"Could not resolve string token 0x{operand.Token:X8} in {Describe(method)} — the scan would under-report.", ex);
                    }

                    yield return (type, method, value);
                }
            }
        }
    }

    private static IEnumerable<MethodBase> Bodies(Type type) =>
        type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared));

    private static bool IsMethodTable(int token) => (token >> 24) is MethodDefTable or MemberRefTable or MethodSpecTable;

    internal static T? Resolve<T>(MethodBase method, int token, Func<Module, int, Type[]?, Type[]?, T?> resolve)
        where T : class
    {
        var typeArgs = method.DeclaringType is { IsGenericType: true } dt ? dt.GetGenericArguments() : null;
        var methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;
        try
        {
            return resolve(method.Module, token, typeArgs, methodArgs);
        }
        catch (Exception ex) when (ex is ArgumentException or BadImageFormatException)
        {
            throw new InvalidOperationException(
                $"Could not resolve token 0x{token:X8} in {Describe(method)} — the scan would under-report.", ex);
        }
    }

    /// <summary>The token operands of one body: method (<c>call</c> …), token (<c>ldtoken</c>) and string (<c>ldstr</c>).</summary>
    private static IEnumerable<(OperandType Kind, int Token)> TokenOperands(MethodBase method) =>
        Instructions(method)
            .Where(i => i.OpCode.OperandType is OperandType.InlineMethod or OperandType.InlineTok or OperandType.InlineString)
            .Select(i => (i.OpCode.OperandType, i.Operand));

    /// <summary>
    /// One decoded IL instruction. <see cref="Operand"/> is the metadata token (method, field, type, string, signature,
    /// <c>ldtoken</c>), the ABSOLUTE branch target, the local / argument index, or the integer constant — whichever the
    /// opcode's operand is (0 for none, a 64-bit or a floating-point one); <see cref="Targets"/> are a <c>switch</c>'s
    /// absolute targets.
    /// </summary>
    internal readonly record struct IlInstruction(int Offset, OpCode OpCode, int Next, int Operand, int[]? Targets);

    /// <summary>Every instruction of one body, in order (empty for a body-less method). Fails loud on a stream it cannot decode.</summary>
    internal static IReadOnlyList<IlInstruction> Instructions(MethodBase method) =>
        Instructions(method.GetMethodBody()?.GetILAsByteArray(), () => Describe(method));

    /// <summary>
    /// THE decoder: every instruction of one IL byte stream, in order (empty for none). <paramref name="where"/> names the
    /// body in a failure. It fails loud on a stream it cannot decode.
    /// </summary>
    internal static IReadOnlyList<IlInstruction> Instructions(byte[]? il, Func<string> where)
    {
        var decoded = new List<IlInstruction>();
        if (il is null)
        {
            return decoded;
        }

        var i = 0;
        while (i < il.Length)
        {
            var at = i;
            OpCode op;
            if (il[i] == 0xFE)
            {
                if (i + 1 >= il.Length)
                {
                    throw new InvalidOperationException($"Truncated two-byte opcode in {where()} at IL_{i:X4}.");
                }

                op = TwoByte[il[i + 1]];
                i += 2;
            }
            else
            {
                op = OneByte[il[i]];
                i += 1;
            }

            if (op.Size == 0)
            {
                throw new InvalidOperationException($"Unknown opcode in {where()} at IL_{at:X4}.");
            }

            var size = OperandSize(op, il, i);
            if (i + size > il.Length)
            {
                throw new InvalidOperationException($"Truncated operand in {where()} at IL_{at:X4}.");
            }

            var next = i + size;
            int[]? targets = null;
            var operand = op.OperandType switch
            {
                OperandType.InlineNone or OperandType.InlineI8 or OperandType.InlineR or OperandType.ShortInlineR => 0,
                OperandType.ShortInlineBrTarget => next + (sbyte)il[i],
                OperandType.InlineBrTarget => next + BitConverter.ToInt32(il, i),
                OperandType.ShortInlineI => op == OpCodes.Unaligned ? il[i] : (sbyte)il[i],
                OperandType.ShortInlineVar => il[i],
                OperandType.InlineVar => BitConverter.ToUInt16(il, i),
                OperandType.InlineSwitch => BitConverter.ToInt32(il, i),
                _ => BitConverter.ToInt32(il, i),
            };

            if (op.OperandType == OperandType.InlineSwitch)
            {
                targets = Enumerable.Range(0, operand).Select(k => next + BitConverter.ToInt32(il, i + 4 + (4 * k))).ToArray();
            }

            decoded.Add(new IlInstruction(at, op, next, operand, targets));
            i = next;
        }

        return decoded;
    }

    private static int OperandSize(OpCode op, byte[] il, int at) => op.OperandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, at)),
        _ => 4,
    };

    internal static string Describe(MethodBase method) => $"{method.DeclaringType?.FullName}.{method.Name}";

    // ── An assembly FILE, read without loading it (task 167's compiled rule) ──────────────────────────────────────────────

    /// <summary>A referenced member. <c>Type</c> is the declaring type's full name ("Ns.Outer+Inner"; a generic instantiation
    /// is named by its definition), <c>Assembly</c> is the assembly that defines it, and <c>Member</c> is its name.</summary>
    internal sealed record FileMemberRef(string Type, string Assembly, string Member);

    /// <summary>One call-like instruction inside <c>Method</c> ("Type::Name") of <c>File</c>.</summary>
    internal sealed record FileUse(string File, string Method, string OpCode, FileMemberRef? Target);

    /// <summary>The opcodes that reference a method: what counts as a method reference (see the remarks).</summary>
    private static readonly IReadOnlySet<string> CallOpCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        "call", "callvirt", "newobj", "ldftn", "ldvirtftn", "jmp",
    };

    /// <summary>
    /// Every call-like instruction (<c>call</c>, <c>callvirt</c>, <c>newobj</c>, <c>ldftn</c>, <c>ldvirtftn</c>, <c>jmp</c>) in
    /// every method body of the assembly at <paramref name="path"/>, with the member it targets. The file is read with
    /// <see cref="System.Reflection.Metadata"/>, so no dependency is loaded and nothing runs. Every lambda, local function and
    /// async state machine is an ordinary method body here, so a call cannot hide behind one.
    /// </summary>
    internal static List<FileUse> FileUses(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var file = Path.GetFileName(path);
        var self = reader.GetString(reader.GetAssemblyDefinition().Name);
        var uses = new List<FileUse>();

        foreach (var handle in reader.MethodDefinitions)
        {
            var method = reader.GetMethodDefinition(handle);
            if (method.RelativeVirtualAddress == 0)
            {
                continue;   // abstract, extern, interface member
            }

            var owner = $"{MetadataTypeName(reader, method.GetDeclaringType())}::{reader.GetString(method.Name)}";
            var body = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes();
            foreach (var instruction in Instructions(body, () => $"{file} {owner}"))
            {
                if (instruction.OpCode.OperandType == OperandType.InlineMethod && CallOpCodes.Contains(instruction.OpCode.Name!))
                {
                    uses.Add(new FileUse(file, owner, instruction.OpCode.Name!,
                        ResolveInFile(reader, self, MetadataTokens.EntityHandle(instruction.Operand))));
                }
            }
        }

        return uses;
    }

    /// <summary>One value load inside <c>Method</c> ("Type::Name") of <c>File</c>: an <c>ldstr</c> (<c>Value</c> is the string) or an
    /// <c>ldsfld</c> (<c>Value</c> is "Type::Field").</summary>
    internal sealed record FileLoad(string File, string Method, string OpCode, string Value);

    /// <summary>
    /// Every <c>ldstr</c> and <c>ldsfld</c> in every method body of the assembly at <paramref name="path"/> (task 030's header-name
    /// rule: a header read by NAME is a string constant, or a <c>static readonly</c> field such as <c>HeaderNames.Authorization</c>,
    /// which is a field load, not a constant, in IL). Read like <see cref="FileUses"/>: nothing is loaded and nothing runs.
    /// </summary>
    internal static List<FileLoad> FileLoads(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var file = Path.GetFileName(path);
        var self = reader.GetString(reader.GetAssemblyDefinition().Name);
        var loads = new List<FileLoad>();

        foreach (var handle in reader.MethodDefinitions)
        {
            var method = reader.GetMethodDefinition(handle);
            if (method.RelativeVirtualAddress == 0)
            {
                continue;
            }

            var owner = $"{MetadataTypeName(reader, method.GetDeclaringType())}::{reader.GetString(method.Name)}";
            var body = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes();
            foreach (var instruction in Instructions(body, () => $"{file} {owner}"))
            {
                if (instruction.OpCode == OpCodes.Ldstr)
                {
                    loads.Add(new FileLoad(file, owner, "ldstr",
                        reader.GetUserString(MetadataTokens.UserStringHandle(instruction.Operand & 0x00FFFFFF))));
                }
                else if (instruction.OpCode == OpCodes.Ldsfld)
                {
                    loads.Add(new FileLoad(file, owner, "ldsfld", FieldInFile(reader, self, MetadataTokens.EntityHandle(instruction.Operand))));
                }
            }
        }

        return loads;
    }

    /// <summary>"Type::Field" for a field token (a definition in this file, or a reference to another assembly's field).</summary>
    private static string FieldInFile(MetadataReader reader, string self, EntityHandle handle)
    {
        switch (handle.Kind)
        {
            case HandleKind.FieldDefinition:
                {
                    var f = reader.GetFieldDefinition((FieldDefinitionHandle)handle);
                    return $"{MetadataTypeName(reader, f.GetDeclaringType())}::{reader.GetString(f.Name)}";
                }

            case HandleKind.MemberReference:
                {
                    var m = reader.GetMemberReference((MemberReferenceHandle)handle);
                    return $"{MetadataEntityType(reader, self, m.Parent).Type}::{reader.GetString(m.Name)}";
                }

            default:
                return "<unknown>";
        }
    }

    private static FileMemberRef? ResolveInFile(MetadataReader reader, string self, EntityHandle handle)
    {
        switch (handle.Kind)
        {
            case HandleKind.MethodDefinition:
                {
                    var m = reader.GetMethodDefinition((MethodDefinitionHandle)handle);
                    return new FileMemberRef(MetadataTypeName(reader, m.GetDeclaringType()), self, reader.GetString(m.Name));
                }

            case HandleKind.MemberReference:
                {
                    var m = reader.GetMemberReference((MemberReferenceHandle)handle);
                    var (type, assembly) = MetadataEntityType(reader, self, m.Parent);
                    return new FileMemberRef(type, assembly, reader.GetString(m.Name));
                }

            case HandleKind.MethodSpecification:
                return ResolveInFile(reader, self, reader.GetMethodSpecification((MethodSpecificationHandle)handle).Method);
            default:
                return null;
        }
    }

    /// <summary>The full name and defining assembly of a type handle. A generic instantiation resolves to its definition.</summary>
    private static (string Type, string Assembly) MetadataEntityType(MetadataReader reader, string self, EntityHandle handle)
    {
        switch (handle.Kind)
        {
            case HandleKind.TypeDefinition:
                return (MetadataTypeName(reader, (TypeDefinitionHandle)handle), self);
            case HandleKind.TypeReference:
                {
                    var r = reader.GetTypeReference((TypeReferenceHandle)handle);
                    var name = reader.GetString(r.Name);
                    var ns = reader.GetString(r.Namespace);
                    switch (r.ResolutionScope.Kind)
                    {
                        case HandleKind.TypeReference:
                            {
                                var (outer, assembly) = MetadataEntityType(reader, self, (EntityHandle)r.ResolutionScope);
                                return ($"{outer}+{name}", assembly);
                            }

                        case HandleKind.AssemblyReference:
                            {
                                var assembly = reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)r.ResolutionScope).Name);
                                return (ns.Length == 0 ? name : $"{ns}.{name}", assembly);
                            }

                        default:
                            return (ns.Length == 0 ? name : $"{ns}.{name}", self);
                    }
                }

            case HandleKind.TypeSpecification:
                {
                    var blob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)handle).Signature);
                    if (blob.ReadSignatureTypeCode() == SignatureTypeCode.GenericTypeInstance)
                    {
                        blob.ReadSignatureTypeCode();   // CLASS or VALUETYPE
                        return MetadataEntityType(reader, self, blob.ReadTypeHandle());
                    }

                    return ("<type-spec>", "?");
                }

            default:
                return ("<unknown>", "?");
        }
    }

    private static string MetadataTypeName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        var name = reader.GetString(type.Name);
        var declaring = type.GetDeclaringType();
        if (!declaring.IsNil)
        {
            return $"{MetadataTypeName(reader, declaring)}+{name}";
        }

        var ns = reader.GetString(type.Namespace);
        return ns.Length == 0 ? name : $"{ns}.{name}";
    }
}
