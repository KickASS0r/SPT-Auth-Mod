using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace SptAuth.Services;

/// <summary>
/// Id and version a server mod gives itself in its IModMetadata class, read from the dll without running any of its code.
/// Read are only the few ways to write a fixed value that <see cref="Fixed"/> lists, in the constructor
/// ("Version { get; init; } = ...") or in the getter ("Version => ..."). Anything else stays null: a wrong number would be worse than none.
/// </summary>
public sealed record ServerModInfo(string? Guid, string? Version)
{
    private static readonly ConcurrentDictionary<(string, long, long), ServerModInfo?> Cache = new();

    private const int MaxCode = 1 << 18, MaxBases = 8;
    private static readonly Value Unreadable = default;

    /// <summary>
    /// A fixed value: a text, or the numbers of a version with its texts. Only the places of the texts are kept until the end:
    /// a damaged dll may name a huge one thousands of times. 0 is never the place of one.
    /// </summary>
    private readonly record struct Value(int Text, bool Numbers = false, int Major = 0, int Minor = 0, int Patch = 0, int Pre = 0, int Build = 0);

    // operand kinds by opcode value; two-byte opcodes start with 0xFE
    private static readonly Dictionary<int, OpCode> Codes = typeof(OpCodes).GetFields()
        .Where(f => f.FieldType == typeof(OpCode)).Select(f => (OpCode)f.GetValue(null)!).ToDictionary(c => c.Value & 0xFFFF);

    /// <summary>Null when the dll holds no mod metadata.</summary>
    public static ServerModInfo? Read(string dll)
    {
        try
        {
            var file = new FileInfo(dll);
            return Cache.GetOrAdd((file.FullName, file.Length, file.LastWriteTimeUtc.Ticks), _ => Parse(dll));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; } // not kept: a locked file can be read next time
    }

    private static ServerModInfo? Parse(string dll)
    {
        try
        {
            using var stream = File.OpenRead(dll);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata) return null;
            var md = pe.GetMetadataReader();
            var named = md.TypeDefinitions.Where(t => IsMetadata(md, md.GetTypeDefinition(t))).ToHashSet();
            if (named.Count == 0) return null;
            foreach (var handle in md.TypeDefinitions)
            {
                if ((md.GetTypeDefinition(handle).Attributes & TypeAttributes.Abstract) != 0) continue;
                // the class itself first, then its base classes in this dll
                var classes = new List<TypeDefinition>();
                var own = new HashSet<EntityHandle>(); // with the first base class outside of this dll
                bool metadata = false;
                for (var t = handle; !t.IsNil && classes.Count < MaxBases;)
                {
                    var type = md.GetTypeDefinition(t);
                    classes.Add(type);
                    own.Add(t);
                    if (!type.BaseType.IsNil) own.Add(type.BaseType);
                    metadata |= named.Contains(t);
                    t = !type.BaseType.IsNil && type.BaseType.Kind == HandleKind.TypeDefinition ? (TypeDefinitionHandle)type.BaseType : default;
                }
                if (!metadata) continue;
                Value? guid = null, version = null;
                int left = MaxCode;
                foreach (var type in classes)
                {
                    Value? ownGuid = null, ownVersion = null, explicitGuid = null, explicitVersion = null;
                    var guidGetter = ExplicitGetter(md, type, "get_ModGuid");
                    var versionGetter = ExplicitGetter(md, type, "get_Version");
                    foreach (var methodHandle in type.GetMethods())
                    {
                        var method = md.GetMethodDefinition(methodHandle);
                        if (method.RelativeVirtualAddress == 0) continue;
                        var name = Name(md, method.Name);
                        var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
                        if ((left -= il.Length) < 0) return null; // no metadata class is that long; methods may also share their code
                        if (methodHandle == guidGetter) explicitGuid = Getter(md, il, false, "") ?? Unreadable;
                        else if (methodHandle == versionGetter) explicitVersion = Getter(md, il, true, "") ?? Unreadable;
                        else if (name == ".ctor")
                        {
                            Value? setGuid = null, setVersion = null;
                            Constructor(md, il, own, ref setGuid, ref setVersion);
                            ownGuid = Both(ownGuid, setGuid);
                            ownVersion = Both(ownVersion, setVersion);
                        }
                        else if (name == "get_ModGuid") ownGuid = Both(ownGuid, Getter(md, il, false, "<ModGuid>k__BackingField"));
                        else if (name == "get_Version") ownVersion = Both(ownVersion, Getter(md, il, true, "<Version>k__BackingField"));
                    }
                    guid ??= explicitGuid ?? ownGuid;
                    version ??= explicitVersion ?? ownVersion;
                }
                return new ServerModInfo(Show(md, guid), Show(md, version));
            }
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException
                                       or ArgumentException or KeyNotFoundException or OverflowException)
        {
            // not a .NET library, damaged or obfuscated: the mod is listed without id
        }
        return null;
    }

    private static bool IsMetadata(MetadataReader md, TypeDefinition type)
    {
        if (Refers(md, type.BaseType, "AbstractModMetadata")) return true;
        foreach (var i in type.GetInterfaceImplementations())
            if (Refers(md, md.GetInterfaceImplementation(i).Interface, "IModMetadata")) return true;
        return false;
    }

    private static bool Refers(MetadataReader md, EntityHandle handle, string name) =>
        !handle.IsNil && handle.Kind == HandleKind.TypeReference && md.StringComparer.Equals(md.GetTypeReference((TypeReferenceHandle)handle).Name, name);

    /// <summary>"Version IModMetadata.Version => ...": the server asks this one, not a property of the same name next to it.</summary>
    private static MethodDefinitionHandle ExplicitGetter(MetadataReader md, TypeDefinition type, string getter)
    {
        foreach (var i in type.GetMethodImplementations())
        {
            var implementation = md.GetMethodImplementation(i);
            if (implementation.MethodDeclaration.Kind != HandleKind.MemberReference || implementation.MethodBody.Kind != HandleKind.MethodDefinition) continue;
            var asked = md.GetMemberReference((MemberReferenceHandle)implementation.MethodDeclaration);
            if (md.StringComparer.Equals(asked.Name, getter) && Refers(md, asked.Parent, "IModMetadata")) return (MethodDefinitionHandle)implementation.MethodBody;
        }
        return default;
    }

    /// <summary>Two constructors with different values: which one runs cannot be seen.</summary>
    private static Value? Both(Value? one, Value? other) => one == null ? other : other == null || one == other ? one : Unreadable;

    /// <summary>
    /// The fixed value that the instructions before <paramref name="end"/> put on the stack, and where they begin:
    /// a text; new Version("1.2.3") and Version.Parse("1.2.3"); new Version(1, 2, 3, "beta", "build").
    /// They follow each other directly, so no condition can lie in between.
    /// </summary>
    private static (Value Value, int Start) Fixed(MetadataReader md, List<(OpCode Code, int Operand)> code, int end, bool version)
    {
        if (!version) return Text(end - 1) is { } text ? (new(text), end - 1) : (Unreadable, -1);
        if (end < 1) return (Unreadable, -1);
        var (last, call) = code[end - 1];
        if (last == OpCodes.Newobj && IsVersion(md, call, ".ctor", TextAndSwitch) || last == OpCodes.Call && IsVersion(md, call, "Parse", TextAndSwitch))
            return Number(end - 2) != null && Text(end - 3) is { } whole ? (new(whole), end - 3) : (Unreadable, -1);
        if (last == OpCodes.Newobj && IsVersion(md, call, ".ctor", NumbersAndTexts)
            && Number(end - 6) is { } major and >= 0 && Number(end - 5) is { } minor and >= 0 && Number(end - 4) is { } patch and >= 0
            && TextOrNull(end - 3) is { } pre && TextOrNull(end - 2) is { } build)
            return (new(0, true, major, minor, patch, pre, build), end - 6);
        return (Unreadable, -1);

        int? Text(int at) => at >= 0 && code[at].Code == OpCodes.Ldstr ? code[at].Operand : null;
        int? TextOrNull(int at) => at >= 0 && code[at].Code == OpCodes.Ldnull ? 0 : Text(at);
        int? Number(int at) => at < 0 ? null : code[at].Code is var c && (c == OpCodes.Ldc_I4 || c == OpCodes.Ldc_I4_S) ? code[at].Operand
            : c.Value >= OpCodes.Ldc_I4_0.Value && c.Value <= OpCodes.Ldc_I4_8.Value ? c.Value - OpCodes.Ldc_I4_0.Value : null;
    }

    private static readonly SignatureTypeCode[] TextAndSwitch = [SignatureTypeCode.String, SignatureTypeCode.Boolean];
    private static readonly SignatureTypeCode[] NumbersAndTexts = [SignatureTypeCode.Int32, SignatureTypeCode.Int32, SignatureTypeCode.Int32, SignatureTypeCode.String, SignatureTypeCode.String];

    /// <summary>A member of the version class that SPT uses, with these parameters; other classes may mean something else by the same text.</summary>
    private static bool IsVersion(MetadataReader md, int token, string name, SignatureTypeCode[] parameters)
    {
        var handle = MetadataTokens.EntityHandle(token);
        if (handle.Kind != HandleKind.MemberReference) return false;
        var member = md.GetMemberReference((MemberReferenceHandle)handle);
        if (!md.StringComparer.Equals(member.Name, name) || !Refers(md, member.Parent, "Version")
            || !md.StringComparer.Equals(md.GetTypeReference((TypeReferenceHandle)member.Parent).Namespace, "SemanticVersioning")) return false;
        var signature = md.GetBlobReader(member.Signature);
        if (signature.ReadSignatureHeader() is not { Kind: SignatureKind.Method, IsGeneric: false } || signature.ReadCompressedInteger() != parameters.Length) return false;
        if (signature.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle) signature.ReadTypeHandle(); // what it returns
        foreach (var parameter in parameters)
            if (signature.ReadSignatureTypeCode() != parameter) return false;
        return true;
    }

    private static void Constructor(MetadataReader md, BlobReader il, HashSet<EntityHandle> own, ref Value? guid, ref Value? version)
    {
        var code = Instructions(il).ToList();
        bool body = false, condition = false; // in the body, after the call of the base constructor, a value may be set in one case only
        for (int i = 0; i < code.Count; i++)
        {
            var (op, operand) = code[i];
            condition |= body && op.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch;
            bool field = op == OpCodes.Stfld;
            if (!field && op != OpCodes.Call && op != OpCodes.Callvirt) continue;
            var name = Member(md, operand);
            body |= !field && name == ".ctor";
            bool isGuid = name == (field ? "<ModGuid>k__BackingField" : "set_ModGuid");
            if (!isGuid && name != (field ? "<Version>k__BackingField" : "set_Version") || !own.Contains(OwnerOf(md, operand))) continue;
            // the constructor that copies a record takes every field from the other object
            if (field && i > 0 && code[i - 1].Code == OpCodes.Ldfld && Member(md, code[i - 1].Operand) == name) continue;
            var (value, start) = Fixed(md, code, i, !isGuid);
            if (condition || start < 1 || code[start - 1].Code != OpCodes.Ldarg_0) value = Unreadable;
            if (isGuid) guid = value;
            else version = value;
        }
    }

    /// <summary>Null when the getter only hands out the field of its property, which the constructor sets.</summary>
    private static Value? Getter(MetadataReader md, BlobReader il, bool version, string field)
    {
        var code = Instructions(il).ToList();
        if (field.Length > 0 && code is [var (self, _), var (load, from), var (end, _)]
            && self == OpCodes.Ldarg_0 && load == OpCodes.Ldfld && end == OpCodes.Ret && Member(md, from) == field) return null;
        int last = code.Count - 1;
        if (last < 1 || code[last].Code != OpCodes.Ret) return Unreadable;
        // a debug build keeps the result in a variable and returns that
        if (code is [.., var (store, _), var (take, _), _] && store == OpCodes.Stloc_0 && take == OpCodes.Ldloc_0) last -= 2;
        var (value, start) = Fixed(md, code, last, version);
        return start == 0 ? value : Unreadable;
    }

    private static EntityHandle OwnerOf(MetadataReader md, int token)
    {
        var handle = MetadataTokens.EntityHandle(token);
        return handle.Kind switch
        {
            HandleKind.FieldDefinition => md.GetFieldDefinition((FieldDefinitionHandle)handle).GetDeclaringType(),
            HandleKind.MethodDefinition => md.GetMethodDefinition((MethodDefinitionHandle)handle).GetDeclaringType(),
            HandleKind.MemberReference => md.GetMemberReference((MemberReferenceHandle)handle).Parent,
            _ => default
        };
    }

    private static readonly string[] Names = [".ctor", "get_ModGuid", "get_Version", "set_ModGuid", "set_Version", "<ModGuid>k__BackingField", "<Version>k__BackingField"];

    /// <summary>One of the names that matter here, else empty; a damaged dll may use a huge one thousands of times.</summary>
    private static string Name(MetadataReader md, StringHandle handle) => Names.FirstOrDefault(n => md.StringComparer.Equals(handle, n)) ?? "";

    private static string Member(MetadataReader md, int token)
    {
        var handle = MetadataTokens.EntityHandle(token);
        return handle.Kind switch
        {
            HandleKind.FieldDefinition => Name(md, md.GetFieldDefinition((FieldDefinitionHandle)handle).Name),
            HandleKind.MethodDefinition => Name(md, md.GetMethodDefinition((MethodDefinitionHandle)handle).Name),
            HandleKind.MemberReference => Name(md, md.GetMemberReference((MemberReferenceHandle)handle).Name),
            _ => ""
        };
    }

    private static string? Show(MetadataReader md, Value? found)
    {
        if (found is not { } value) return null;
        if (!value.Numbers) return Text(value.Text);
        return $"{value.Major}.{value.Minor}.{value.Patch}{(Text(value.Pre) is { } pre ? "-" + pre : "")}{(Text(value.Build) is { } build ? "+" + build : "")}";

        string? Text(int place) => place != 0 && md.GetUserString(MetadataTokens.UserStringHandle(place & 0xFFFFFF)).Trim() is { Length: > 0 } text ? text : null;
    }

    /// <summary>Without those that do nothing, like the jump to the next one in a debug build. The operand is a token or a number; others are of no interest.</summary>
    private static IEnumerable<(OpCode Code, int Operand)> Instructions(BlobReader il)
    {
        while (il.RemainingBytes > 0)
        {
            int value = il.ReadByte();
            if (value == 0xFE) value = value << 8 | il.ReadByte();
            var code = Codes[value];
            int token = 0;
            switch (code.OperandType)
            {
                case OperandType.InlineNone: break;
                case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI: token = il.ReadSByte(); break;
                case OperandType.ShortInlineVar: il.ReadByte(); break;
                case OperandType.InlineVar: il.ReadInt16(); break;
                case OperandType.InlineI8 or OperandType.InlineR: il.ReadInt64(); break;
                case OperandType.InlineSwitch:
                    int targets = il.ReadInt32();
                    if (targets < 0 || targets > il.RemainingBytes / 4) throw new BadImageFormatException(); // a negative one would lead back, forever
                    il.Offset += targets * 4;
                    break;
                default: token = il.ReadInt32(); break;
            }
            if (code != OpCodes.Nop && !(code == OpCodes.Br_S && token == 0)) yield return (code, token);
        }
    }
}
