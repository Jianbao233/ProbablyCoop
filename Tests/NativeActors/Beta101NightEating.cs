using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

internal static class Beta101NightEating
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    internal static void Run(Assembly mod)
    {
        Type Coop(string name) => mod.GetType("ProbablyCoop." + name, throwOnError: true)!;
        MethodInfo Method(Type type, string name) => type.GetMethod(name, Any) ?? throw new MissingMethodException(type.FullName, name);
        var eating = Coop("NativeActorNightEating");
        var getter = Method(eating, "GetBalance");
        var setter = Method(eating, "SetBalance");
        var transform = Method(eating, "Transpiler");
        var native = typeof(StartingPerkContent);
        var balance = typeof(PlayerStore).GetField("nightEatingBalance", Any)!;
        foreach (var (name, reads) in new[] { ("HandleNightEating", 2), ("AddNightEatingKcal", 1) })
        {
            var target = Method(native, name);
            var code = ((IEnumerable<CodeInstruction>)transform.Invoke(null,
                new object[] { PatchProcessor.GetOriginalInstructions(target), target })!).ToList();
            Check(code.Count(instruction => instruction.Calls(getter)) == reads &&
                code.Count(instruction => instruction.Calls(setter)) == 1 &&
                !code.Any(instruction => Equals(instruction.operand, balance)), "checked all native balance sites in " + name);
        }

        var transition = Method(Coop("NativeActorNightIntegration+NightBoundary"), "Transpiler");
        var transformedNight = (IEnumerable<CodeInstruction>)transition.Invoke(null,
            new object[] { PatchProcessor.GetOriginalInstructions(Method(typeof(PlayerStore), nameof(PlayerStore.EndNight))) })!;
        Check(transformedNight.Count(instruction => instruction.Calls(Method(eating, "Run"))) == 1,
            "native EndNight hands off the perk once");

        var store = RawStore(balance);
        var unrelated = RawStore(balance);
        balance.SetValue(unrelated, -200);
        var actorState = Method(Coop("NativeActorState"), "CreateDefault").Invoke(null, null);
        var runType = Coop("NativeActorRun");
        using var run = (IDisposable)Activator.CreateInstance(runType, Any, null, new[] { store, actorState }, null)!;
        var sessionType = Coop("NativeActorSession");
        var session = RuntimeHelpers.GetUninitializedObject(sessionType);
        sessionType.GetField("<Store>k__BackingField", Any)!.SetValue(session, store);
        sessionType.GetField("<Run>k__BackingField", Any)!.SetValue(session, run);
        var partnerBalance = sessionType.GetProperty("PartnerNightEatingBalance", Any)!;
        partnerBalance.SetValue(session, 200);
        var current = sessionType.GetField("<Current>k__BackingField", Any)!;
        current.SetValue(null, session);
        try
        {
            int Get(PlayerStore player) => (int)getter.Invoke(null, new object[] { player })!;
            void Set(PlayerStore player, int value) => setter.Invoke(null, new object[] { player, value });
            using ((IDisposable)Method(runType, "Enter").Invoke(run,
                new[] { Enum.ToObject(Coop("NativeActorRun+Slot"), 1) })!)
            {
                Check(Get(store) == 200 && Get(unrelated) == -200, "partner scope routes only the exact active shop");
                Set(store, 800);
                Check(Get(store) == 800 && (int)balance.GetValue(store)! == 350, "partner pill affects only partner balance");
                try { Set(store, 2001); throw new InvalidOperationException("accepted malformed partner balance"); }
                catch (TargetInvocationException error) when (error.InnerException is InvalidDataException) { }
            }
            Set(store, 150);
            Check(Get(store) == 150 && (int)partnerBalance.GetValue(session)! == 800, "host remains native after partner exit");
        }
        finally { current.SetValue(null, null); }
        Console.WriteLine("PASS 101 personal night eating routes actual native field sites and preserves the host balance");
    }

    private static PlayerStore RawStore(FieldInfo balance)
    {
        var store = (PlayerStore)RuntimeHelpers.GetUninitializedObject(typeof(PlayerStore));
        store.runID = Guid.NewGuid().ToString("D");
        store.saveSlotId = 0;
        balance.SetValue(store, 350);
        return store;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Night eating: " + message);
    }
}
