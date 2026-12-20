using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using Il2CppInterop.Common;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.Structs;
using Il2CppInterop.Runtime.Structs.VersionSpecific.MethodInfo;
using Microsoft.Extensions.Logging;
using Mono.Cecil;
using MonoMod.Cil;
using MonoMod.Core;
using MonoMod.Utils;

namespace Il2CppInterop.HarmonySupport;

internal sealed class Il2CppInteropDetour : ICoreDetourWithClone
{
    private static readonly MethodInfo ReportExceptionMethodInfo
        = typeof(Il2CppInteropDetour).GetMethod(nameof(ReportException), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo IsInstanceOfMethodInfo
        = typeof(Il2CppInteropDetour).GetMethod(nameof(IsInstanceOf), BindingFlags.NonPublic | BindingFlags.Static)!;

    // Holds the original entry point for the identical code folding fallback in the thunk
    private readonly IntPtr _origEntrypointCell = Marshal.AllocHGlobal(IntPtr.Size);

    internal readonly INativeMethodInfoStruct _nativeSourceClone;
    private readonly Delegate _thunkDelegate;

    internal ICoreDetour? _detour;
    internal ICoreNativeDetour? _nativeDetour;

    public MethodBase Source { get; }
    public INativeMethodInfoStruct NativeSource { get; }
    public MethodBase Target { get; }

    public bool IsApplied => _nativeDetour?.IsApplied ?? false;

    public DynamicMethodDefinition SourceMethodCloneIL { get; private set; }
    public MethodInfo SourceMethodClone { get; private set; }

    [RequiresUnreferencedCode("")]
    [RequiresDynamicCode("")]
    public Il2CppInteropDetour(MethodBase source, INativeMethodInfoStruct nativeSource, MethodBase target)
    {
        Source = source;
        NativeSource = nativeSource;
        Target = target;

        _nativeSourceClone = UnityVersionHandler.NewMethod();
        unsafe
        {
            Buffer.MemoryCopy(NativeSource.MethodInfoPointer, _nativeSourceClone.MethodInfoPointer, UnityVersionHandler.MethodSize(), UnityVersionHandler.MethodSize());
        }

        SourceMethodCloneIL = CopyOriginal();
        SourceMethodClone = SourceMethodCloneIL.Generate();

        try
        {
            var thunk = GenerateNativeToManagedThunk().Generate();
            var thunkDelegateType = TrampolineBuilder.GetOrCreateDelegateType((MethodInfo)source);
            _thunkDelegate = thunk.CreateDelegate(thunkDelegateType);
        }
        catch (Exception e)
        {
            Logger.Instance.LogError(e, "Exception during generating native to managed thunk");
            throw;
        }
    }

    [RequiresUnreferencedCode("")]
    [RequiresDynamicCode("")]
    private DynamicMethodDefinition CopyOriginal()
    {
        try
        {
            var dmd = new DynamicMethodDefinition(Source);
            dmd.Definition.Name = "RuntimeModified_" + dmd.Definition.Name;

            var cursor = new ILCursor(new ILContext(dmd.Definition));

            foreach (var instr in cursor.Instrs)
            {
                if (instr.OpCode != Mono.Cecil.Cil.OpCodes.Call ||
                    instr.Operand is not MethodReference methodRef)
                    continue;

                var name = methodRef.Name;

                if (name.StartsWith("UnsafeInvoke_", StringComparison.Ordinal))
                {
                    instr.Operand = ProcessWrapper(methodRef, "UnsafeImplementation_");
                }
                else if (name.StartsWith("UnsafeConstruct", StringComparison.Ordinal))
                {
                    instr.Operand = ProcessWrapper(methodRef, "UnsafeConstructor");
                }
                else if (name.StartsWith("UnsafeImplementation_", StringComparison.Ordinal) || name.StartsWith("UnsafeConstructor", StringComparison.Ordinal))
                {
                    instr.Operand = ProcessPointerPatchedLeaf(methodRef);
                }
            }

            return dmd;
        }
        catch (Exception e)
        {
            Logger.Instance.LogError(e, "Exception during creating runtime modified original");
            throw;
        }
    }

    [RequiresUnreferencedCode("")]
    [RequiresDynamicCode("")]
    private MethodInfo ProcessWrapper(MethodReference outerRef, string innerPrefix)
    {
        var dmd = CreateWrappedDMD(outerRef);
        var cursor = new ILCursor(new ILContext(dmd.Definition));

        foreach (var instr in cursor.Instrs)
        {
            if (instr.OpCode == Mono.Cecil.Cil.OpCodes.Call &&
                instr.Operand is MethodReference inner &&
                inner.Name.StartsWith(innerPrefix, StringComparison.Ordinal))
            {
                instr.Operand = ProcessPointerPatchedLeaf(inner);
            }
        }

        return dmd.Generate();
    }

    [RequiresUnreferencedCode("")]
    [RequiresDynamicCode("")]
    private MethodInfo ProcessPointerPatchedLeaf(MethodReference leafRef)
    {
        var dmd = CreateWrappedDMD(leafRef);
        var cursor = new ILCursor(new ILContext(dmd.Definition));

        cursor.Goto(0)
            .GotoNext(x =>
                x.MatchLdsfld(Il2CppInternalsAccess
                    .GetIl2CppMethodInfoPointerFieldForGeneratedMethod(Source)!))
            .Remove();

        var ptr = _nativeSourceClone.Pointer.ToInt64();

        cursor.Emit(Mono.Cecil.Cil.OpCodes.Ldc_I8, ptr)
            .Emit(Mono.Cecil.Cil.OpCodes.Conv_I);

        return dmd.Generate();
    }

    private DynamicMethodDefinition CreateWrappedDMD(MethodReference methodRef)
    {
        var dmd = new DynamicMethodDefinition(methodRef.ResolveReflection());
        dmd.Definition.Name = "RuntimeModified_" + dmd.Definition.Name;
        return dmd;
    }

    [RequiresDynamicCode("")]
    [SuppressMessage("AOT", "IL3051:'RequiresDynamicCodeAttribute' annotations must match across all interface implementations or overrides.", Justification = "The constructor for this class requires dynamic code generation, which warns the user before this method can ever be called.")]
    public void Apply()
    {
        if (NativeSource.MethodPointer == default)
        {
            Logger.Instance.LogWarning("Method pointer for {Source} was null", Source.Name);
            return;
        }

        // Unpatch an existing detour if it exists
        if (_nativeDetour != null)
        {
            // Point back to the original method before we unpatch
            _nativeSourceClone.MethodPointer = NativeSource.MethodPointer;
            _nativeDetour.Dispose();
        }

        _detour = DetourFactory.Current.CreateDetour(Source, Target);

        _nativeDetour = DetourFactory.Current.CreateNativeDetour(NativeSource.MethodPointer, Marshal.GetFunctionPointerForDelegate(_thunkDelegate));
        if (!_nativeDetour.HasOrigEntrypoint)
        {
            throw new Exception("HasOrigEntrypoint has to be true");
        }
        _nativeSourceClone.MethodPointer = _nativeDetour.OrigEntrypoint;
        Marshal.WriteIntPtr(_origEntrypointCell, _nativeDetour.OrigEntrypoint);
    }

    public void Undo()
    {
        _detour?.Undo();
        _nativeDetour?.Undo();
    }

    public void Dispose()
    {
        _detour?.Dispose();
        _nativeDetour?.Dispose();

        Marshal.FreeHGlobal(_nativeSourceClone.Pointer);
        Marshal.FreeHGlobal(_origEntrypointCell);
    }

    private static Type GetReturnType(MethodBase methodOrConstructor)
    {
        return methodOrConstructor is ConstructorInfo ? typeof(void) : ((MethodInfo)methodOrConstructor).ReturnType;
    }

    [RequiresUnreferencedCode("")]
    [RequiresDynamicCode("")]
    private DynamicMethodDefinition GenerateNativeToManagedThunk()
    {
        // managedParams are the interop types used on the managed side
        // unmanagedParams are IntPtr references that are used by IL2CPP compiled assembly
        var paramStartIndex = 0;

        var managedReturnType = GetReturnType(Source);
        var unmanagedReturnType = TrampolineBuilder.GetNativeType(managedReturnType);

        // Structs are returned by value through the native struct type from TrampolineBuilder (the same type the thunk's
        // delegate is declared with), so the runtime applies the platform's convention for large returns: a hidden
        // buffer in rcx (Windows x64), rdi (System V x64) or x8 (ARM64, which isn't an argument register and can't be
        // emulated with an extra parameter).
        if (!Source.IsStatic)
        {
            paramStartIndex++;
        }

        var managedParams = Source.GetParameters().Select(x => x.ParameterType).ToArray();
        var unmanagedParams =
            new Type[managedParams.Length + paramStartIndex +
                     1]; // +1 for methodInfo at the end

        if (!Source.IsStatic)
        {
            unmanagedParams[paramStartIndex - 1] = typeof(IntPtr);
        }

        unmanagedParams[^1] = typeof(Il2CppMethodInfo*);
        Array.Copy(managedParams.Select(TrampolineBuilder.GetNativeType).ToArray(), 0,
            unmanagedParams, paramStartIndex, managedParams.Length);

        var dmd = new DynamicMethodDefinition("(il2cpp -> managed) " + Source.Name,
            unmanagedReturnType,
            unmanagedParams
        );

        var il = dmd.GetILGenerator();

        // Identical code folding: another method may share this native body, so forward its calls to the original
        var declaringClass = !Source.IsStatic && !Source.DeclaringType!.IsValueType
            ? Il2CppType.GetClassPointer(Source.DeclaringType)
            : IntPtr.Zero;
        if (declaringClass != IntPtr.Zero)
        {
            var managedCall = il.DefineLabel();
            il.Emit(OpCodes.Ldarg, paramStartIndex - 1);
            il.Emit(OpCodes.Ldc_I8, declaringClass.ToInt64());
            il.Emit(OpCodes.Conv_I);
            il.Emit(OpCodes.Call, IsInstanceOfMethodInfo);
            il.Emit(OpCodes.Brtrue, managedCall);
            for (var i = 0; i < unmanagedParams.Length; i++)
            {
                il.Emit(OpCodes.Ldarg, i);
            }
            il.Emit(OpCodes.Ldc_I8, _origEntrypointCell.ToInt64());
            il.Emit(OpCodes.Conv_I);
            il.Emit(OpCodes.Ldind_I);
            EmitUnmanagedCalli(dmd, unmanagedReturnType, unmanagedParams);
            il.Emit(OpCodes.Ret);
            il.MarkLabel(managedCall);
        }

        il.BeginExceptionBlock();

        if (!Source.IsStatic)
        {
            EmitConvertArgumentToManaged(il, paramStartIndex - 1, Source.DeclaringType!);
        }

        for (var i = 0; i < managedParams.Length; ++i)
        {
            EmitConvertArgumentToManaged(il, i + paramStartIndex, managedParams[i]);
        }

        // Run the managed method
        il.Emit(OpCodes.Call, Target);

        // Store the managed return type temporarily (if there was one)
        LocalBuilder? managedReturnVariable = null;
        if (managedReturnType != typeof(void))
        {
            managedReturnVariable = il.DeclareLocal(managedReturnType);
            il.Emit(OpCodes.Stloc, managedReturnVariable);
        }

        // Handle any lingering exceptions
        il.BeginCatchBlock(typeof(Exception));
        il.Emit(OpCodes.Call, ReportExceptionMethodInfo);
        il.EndExceptionBlock();

        // Convert the return value back to an IL2CPP friendly type (if there was a return value), and then return
        if (managedReturnVariable != null)
        {
            var unmanagedReturnVariable = il.DeclareLocal(unmanagedReturnType);
            il.Emit(OpCodes.Ldloc, managedReturnVariable);
            il.Emit(OpCodes.Ldloca, unmanagedReturnVariable);
            il.Emit(OpCodes.Call, typeof(Il2CppType).GetMethod(nameof(Il2CppType.WriteToPointer))!.MakeGenericMethod(managedReturnType));
            il.Emit(OpCodes.Ldloc, unmanagedReturnVariable);
        }
        il.Emit(OpCodes.Ret);

        return dmd;
    }

    // MonoMod's ILGenerator doesn't support unmanaged calli
    private static void EmitUnmanagedCalli(DynamicMethodDefinition dmd, Type returnType, Type[] parameterTypes)
    {
        var module = dmd.Definition.Module;
        var callSite = new CallSite(module.ImportReference(returnType)) { CallingConvention = MethodCallingConvention.C };
        foreach (var parameterType in parameterTypes)
        {
            callSite.Parameters.Add(new ParameterDefinition(module.ImportReference(parameterType)));
        }
        dmd.Definition.Body.Instructions.Add(Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Calli, callSite));
    }

    private static bool IsInstanceOf(IntPtr obj, IntPtr klass) =>
        obj == IntPtr.Zero || IL2CPP.il2cpp_class_is_assignable_from(klass, IL2CPP.il2cpp_object_get_class(obj));

    private static void ReportException(Exception ex) =>
        Logger.Instance.LogError(ex, "During invoking native->managed trampoline");

    [RequiresDynamicCode("")]
    private static void EmitConvertArgumentToManaged(ILGenerator il,
        int argIndex,
        Type managedParamType)
    {
        il.Emit(OpCodes.Ldarga, argIndex);
        il.Emit(OpCodes.Call, typeof(Il2CppType).GetMethod(nameof(Il2CppType.ReadFromPointer))!.MakeGenericMethod(managedParamType));
    }
}
