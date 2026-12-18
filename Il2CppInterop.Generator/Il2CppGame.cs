using AssetRipper.Primitives;
using Cpp2IL.Core;
using Cpp2IL.Core.Api;
using Cpp2IL.Core.InstructionSets;
using Cpp2IL.Core.ProcessingLayers;
using Cpp2IL.Plugin.StrippedCodeRegSupport;
using LibCpp2IL;

namespace Il2CppInterop.Generator;

public static class Il2CppGame
{
    static Il2CppGame()
    {
        InstructionSetRegistry.RegisterInstructionSet<X86InstructionSet>(DefaultInstructionSets.X86_32);
        InstructionSetRegistry.RegisterInstructionSet<X86InstructionSet>(DefaultInstructionSets.X86_64);
        InstructionSetRegistry.RegisterInstructionSet<WasmInstructionSet>(DefaultInstructionSets.WASM);
        InstructionSetRegistry.RegisterInstructionSet<ArmV7InstructionSet>(DefaultInstructionSets.ARM_V7);
        InstructionSetRegistry.RegisterInstructionSet<NewArmV8InstructionSet>(DefaultInstructionSets.ARM_V8);

        LibCpp2IlBinaryRegistry.RegisterBuiltInBinarySupport();

        new StrippedCodeRegSupportPlugin().OnLoad();
    }

    public static void Process(string gameExePath, string outputFolder, Cpp2IlOutputFormat outputFormat, List<Cpp2IlProcessingLayer> processingLayers, KeyValuePair<string, string>[] extraData)
    {
        Process(gameExePath, processingLayers, extraData);

        outputFormat.DoOutput(Cpp2IlApi.CurrentAppContext!, outputFolder);
    }

    public static void Process(string gameExePath, List<Cpp2IlProcessingLayer> processingLayers, KeyValuePair<string, string>[] extraData)
    {
        var gameExeName = Path.GetFileNameWithoutExtension(gameExePath);

        var gameDirectory = Path.GetDirectoryName(gameExePath)!;

        var GameDataPath = Path.Join(gameDirectory, $"{gameExeName}_Data");

        var GameAssemblyPath = GetGameAssemblyPath(gameDirectory);

        var MetaDataPath = Path.Join(GameDataPath, "il2cpp_data", "Metadata", "global-metadata.dat");

        ProcessFiles(GameAssemblyPath, MetaDataPath, GameDataPath, processingLayers, extraData);
    }

    /// <summary>
    /// Processes a game from explicit file locations, for layouts other than a desktop player next to its executable.
    /// For an Android player: <c>lib/arm64-v8a/libil2cpp.so</c>,
    /// <c>assets/bin/Data/Managed/Metadata/global-metadata.dat</c> and <c>assets/bin/Data</c>.
    /// </summary>
    /// <param name="binaryPath">The IL2CPP binary (GameAssembly.dll, GameAssembly.so, libil2cpp.so, ...).</param>
    /// <param name="metadataPath">global-metadata.dat</param>
    /// <param name="dataDirectory">The player's data directory, used to determine the Unity version (from globalgamemanagers or data.unity3d) when <paramref name="unityVersion"/> is null.</param>
    /// <param name="unityVersion">The Unity version, if already known.</param>
    public static void ProcessFiles(string binaryPath, string metadataPath, string dataDirectory, string outputFolder, Cpp2IlOutputFormat outputFormat,
        List<Cpp2IlProcessingLayer> processingLayers, KeyValuePair<string, string>[] extraData, UnityVersion? unityVersion = null)
    {
        ProcessFiles(binaryPath, metadataPath, dataDirectory, processingLayers, extraData, unityVersion);

        outputFormat.DoOutput(Cpp2IlApi.CurrentAppContext!, outputFolder);
    }

    /// <inheritdoc cref="ProcessFiles(string, string, string, string, Cpp2IlOutputFormat, List{Cpp2IlProcessingLayer}, KeyValuePair{string, string}[], UnityVersion?)"/>
    public static void ProcessFiles(string binaryPath, string metadataPath, string dataDirectory,
        List<Cpp2IlProcessingLayer> processingLayers, KeyValuePair<string, string>[] extraData, UnityVersion? unityVersion = null)
    {
        var UnityVersion = unityVersion ?? Cpp2IlApi.DetermineUnityVersion(null, dataDirectory);

        Cpp2IlApi.InitializeLibCpp2Il(binaryPath, metadataPath, UnityVersion, false);

        foreach ((var key, var value) in extraData)
        {
            Cpp2IlApi.CurrentAppContext.PutExtraData(key, value);
        }

        foreach (var cpp2IlProcessingLayer in processingLayers)
        {
            cpp2IlProcessingLayer.PreProcess(Cpp2IlApi.CurrentAppContext, processingLayers);
        }

        foreach (var cpp2IlProcessingLayer in processingLayers)
        {
            cpp2IlProcessingLayer.Process(Cpp2IlApi.CurrentAppContext);
        }
    }

    private static string GetGameAssemblyPath(string gameDirectory)
    {
        foreach (var fileName in (ReadOnlySpan<string>)["GameAssembly.dll", "GameAssembly.dylib", "GameAssembly.so"])
        {
            var path = Path.Join(gameDirectory, fileName);
            if (File.Exists(path))
                return path;
        }
        throw new FileNotFoundException("Could not find GameAssembly binary in game directory.");
    }

    public static List<Cpp2IlProcessingLayer> GetDefaultProcessingLayers() =>
    [
        new AttributeAnalysisProcessingLayer(), // Needed for recovery of unmanaged constraints
        //new StableRenamingProcessingLayer(),
        new OverrideRenamingProcessingLayer(), // Must be before CleanRenamingProcessingLayer
        new UnstripProcessingLayer(), // Can be disabled for performance during development
        new InterfaceOverrideProcessingLayer(),
        new InvalidFieldRemovalProcessingLayer(),
        new AttributesOverrideProcessingLayer(), // Must be before Il2CppRenamingProcessingLayer
        new Il2CppRenamingProcessingLayer(),
        new CleanRenamingProcessingLayer(),
        new ConflictRenamingProcessingLayer(),
        new PublicizerProcessingLayer(),
        new MscorlibAssemblyInjectionProcessingLayer(),
        new KnownTypeAssignmentProcessingLayer(),
        new ReferenceAssemblyInjectionProcessingLayer(),
        new InvisibleInterfaceProcessingLayer(),
        new ObjectInterfaceProcessingLayer(),
        new ReferenceReplacementProcessingLayer(),
        new AttributeRemovalProcessingLayer(),
        new IndexerAttributeInjectionProcessingLayer(),
        new PointerConstructorProcessingLayer(),
        new Il2CppTypeConstraintProcessingLayer(),
        new InitializationClassProcessingLayer(),
        new MarshallingProcessingLayer(),
        new BoxingProcessingLayer(),
        new PrimitiveImplicitConversionProcessingLayer(),
        new EnumProcessingLayer(),
        new ObjectOverridesProcessingLayer(),
        new ObjectInternalsProcessingLayer(),
        new MemberAttributeProcessingLayer(),
        new FieldAccessorProcessingLayer(),
        new EventProcessingLayer(),
        new ExceptionHierarchyProcessingLayer(),
        new MethodInvokerProcessingLayer(),
        new MethodBodyTranslationProcessingLayer(),
        new NativeMethodBodyProcessingLayer(),
        new PredefinedMethodBodyProcessingLayer(),
        new DelegateConversionProcessingLayer(),
        new ByRefParameterOverloadProcessingLayer(),
        new UserFriendlyOverloadProcessingLayer(),
        new SystemInterfaceProcessingLayer(),
        new ConstantInitializationProcessingLayer(),
        new StaticConstructorProcessingLayer(),
    ];
}
