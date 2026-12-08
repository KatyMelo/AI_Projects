using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace WalkUpReplica.Core;

public sealed record CdsAssemblyMetadata(string Path, string Name, Version Version, string Sha256);
public sealed record CdsContractFinding(string Type, string Method, string ExpectedSignature,
    IReadOnlyList<string> Matches, IReadOnlyList<string> OtherSignatures);
public sealed record CdsContractReport(IReadOnlyList<CdsAssemblyMetadata> Assemblies, IReadOnlyList<CdsContractFinding> Findings);

public static class CdsContractInspector
{
    private const string Core = "Agilent.OpenLAB.Acquisition.AutomationCore.";
    private const string Instrument = "Agilent.OpenLAB.Acquisition.AutomationInstrument.";
    private const string Shared = "Agilent.OpenLab.SharedServices.";
    private const string Void = "System.Void";
    private const string String = "System.String";
    private const string Bool = "System.Boolean";
    private const string Double = "System.Double";

    private sealed record Expected(string Type, string Method, string ReturnType, params string[] Parameters)
    {
        public string Signature => Format(ReturnType, Parameters);
    }

    private static readonly Expected[] ExpectedMembers =
    [
        new(Shared + "Connection", ".ctor", Void, String, String),
        new(Instrument + "InstrumentController", ".ctor", Void),
        new(Instrument + "IInstrumentController", "EstablishConnection", Bool, String, String, String, String),
        new(Instrument + "IInstrumentController", "CanTakeInstrumentControl", Bool),
        new(Instrument + "IInstrumentController", "TakeInstrumentControl", Instrument + "ITakeControl"),
        new(Instrument + "IInstrumentController", "SubmitSingleRun", Core + "RunSubmissionResult", Core + "SingleRunParams"),
        new(Core + "SingleRunParams", ".ctor", Void),
        new(Core + "SingleRunParams", "set_AcquisitionMethod", Void, String),
        new(Core + "SingleRunParams", "set_SelectedInjection", Void, Core + "InjectionSource"),
        new(Core + "SingleRunParams", "set_ResultPath", Void, String),
        new(Core + "SingleRunParams", "set_ResultFilename", Void, String),
        new(Core + "SingleRunParams", "set_SampleLocation", Void, String),
        new(Core + "SingleRunParams", "set_UseMethodInjectionVolume", Void, Bool),
        new(Core + "SingleRunParams", "set_InjectionVolume", Void, Double),
        new(Core + "SingleRunParams", "set_SampleName", Void, String),
        new(Core + "SingleRunParams", "set_UserTicket", Void, String),
        new(Core + "SingleRunParams", "set_SamplePrepMethod", Void, String),
        new(Core + "SingleRunParams", "set_SampleDescription", Void, String)
    ];

    public static CdsContractReport Inspect(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0) throw new ArgumentException("请至少选择一个程序集。");
        var assemblies = new List<CdsAssemblyMetadata>();
        var found = new Dictionary<(string Type, string Method), List<(string Path, string Signature)>>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("程序集路径不能为空。");
            var fullPath = Path.GetFullPath(path);
            if (!seenPaths.Add(fullPath)) throw new ArgumentException("程序集路径重复。");
            InspectAssembly(fullPath, assemblies, found);
        }

        var findings = ExpectedMembers.Select(expected =>
        {
            found.TryGetValue((expected.Type, expected.Method), out var candidates);
            candidates ??= [];
            return new CdsContractFinding(expected.Type, expected.Method, expected.Signature,
                candidates.Where(item => item.Signature == expected.Signature).Select(item => item.Path).Distinct().ToArray(),
                candidates.Where(item => item.Signature != expected.Signature)
                    .Select(item => $"{item.Path}: {item.Signature}").Distinct().ToArray());
        }).ToArray();
        return new CdsContractReport(assemblies, findings);
    }

    private static void InspectAssembly(string path, List<CdsAssemblyMetadata> assemblies,
        Dictionary<(string Type, string Method), List<(string Path, string Signature)>> found)
    {
        using var stream = File.OpenRead(path);
        var hash = Convert.ToHexString(SHA256.HashData(stream));
        stream.Position = 0;
        try
        {
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            if (!pe.HasMetadata) throw new InvalidDataException($"不是 .NET 程序集：{path}");
            var reader = pe.GetMetadataReader();
            if (!reader.IsAssembly) throw new InvalidDataException($"不是 .NET 程序集：{path}");
            var assembly = reader.GetAssemblyDefinition();
            assemblies.Add(new CdsAssemblyMetadata(path, reader.GetString(assembly.Name), assembly.Version, hash));
            var provider = new SignatureNames();
            var relevant = ExpectedMembers.Select(item => item.Type).ToHashSet(StringComparer.Ordinal);
            foreach (var handle in reader.TypeDefinitions)
            {
                var type = reader.GetTypeDefinition(handle);
                var typeName = TypeName(reader.GetString(type.Namespace), reader.GetString(type.Name));
                if (!relevant.Contains(typeName)) continue;
                foreach (var methodHandle in type.GetMethods())
                {
                    var method = reader.GetMethodDefinition(methodHandle);
                    var name = reader.GetString(method.Name);
                    if (!ExpectedMembers.Any(item => item.Type == typeName && item.Method == name)) continue;
                    var signature = method.DecodeSignature(provider, null);
                    var accessible = (type.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.Public
                        && (method.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public
                        && (method.Attributes & MethodAttributes.Static) == 0 && signature.GenericParameterCount == 0;
                    var text = Format(signature.ReturnType, signature.ParameterTypes);
                    if (!accessible) text += " [不是公开实例方法]";
                    var key = (typeName, name);
                    if (!found.TryGetValue(key, out var candidates))
                    {
                        candidates = [];
                        found.Add(key, candidates);
                    }
                    candidates.Add((path, text));
                }
            }
        }
        catch (BadImageFormatException ex)
        {
            throw new InvalidDataException($"程序集格式无效：{path}", ex);
        }
    }

    private static string Format(string result, IEnumerable<string> parameters) => $"{result} ({string.Join(", ", parameters)})";
    private static string TypeName(string ns, string name) => string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";

    private sealed class SignatureNames : ISignatureTypeProvider<string, object?>
    {
        public string GetPrimitiveType(PrimitiveTypeCode code) => code switch
        {
            PrimitiveTypeCode.Void => Void,
            PrimitiveTypeCode.String => String,
            PrimitiveTypeCode.Boolean => Bool,
            PrimitiveTypeCode.Double => Double,
            _ => $"System.{code}"
        };
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            var type = reader.GetTypeDefinition(handle);
            return TypeName(reader.GetString(type.Namespace), reader.GetString(type.Name));
        }
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            var type = reader.GetTypeReference(handle);
            return TypeName(reader.GetString(type.Namespace), reader.GetString(type.Name));
        }
        public string GetTypeFromSpecification(MetadataReader reader, object? context, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, context);
        public string GetSZArrayType(string elementType) => $"{elementType}[]";
        public string GetArrayType(string elementType, ArrayShape shape) => $"{elementType}[{new string(',', shape.Rank - 1)}]";
        public string GetByReferenceType(string elementType) => $"{elementType}&";
        public string GetPointerType(string elementType) => $"{elementType}*";
        public string GetPinnedType(string elementType) => $"{elementType} pinned";
        public string GetGenericTypeParameter(object? context, int index) => $"!{index}";
        public string GetGenericMethodParameter(object? context, int index) => $"!!{index}";
        public string GetGenericInstantiation(string genericType, System.Collections.Immutable.ImmutableArray<string> typeArguments) =>
            $"{genericType}<{string.Join(", ", typeArguments)}>";
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) =>
            $"{unmodifiedType} {(isRequired ? "modreq" : "modopt")}({modifier})";
        public string GetFunctionPointerType(MethodSignature<string> signature) =>
            $"fnptr {Format(signature.ReturnType, signature.ParameterTypes)}";
    }
}
