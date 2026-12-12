using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace ProbablyCoop;

internal sealed partial class NativeWorld
{
    internal void OpenMachineCancellationChoice(GameItem machine, string question, string yes, string no, Action confirm)
    {
        string equipment = OwnerControlProof(machine);
        var choice = ItemDirectory.CreateEmptyItem("probably_coop_machine_cancel").SetSpriteAndShape("Items/items_tool", "postit");
        choice.name = yes;
        choice.SetAllMayFalse();
        choice.EnableTag("CHOICE_PREVIEW_TAG");
        CaptureNativeChoice(new List<GameItem> { choice }, question, _ =>
        {
            if (machine.parentInventory != null && !HandTouches(machine) && OwnerControlProof(machine) == equipment &&
                machine.MayActivateSlotItem() && machine.CanActivateSlotItem()) confirm();
            return true;
        }, null, no, ButtonElement.Color.Red, disabled: false, response: false);
    }
}

internal static class NativeMachineCancel
{
    private sealed class JobRevision { internal ulong Value; }
    private static readonly ConditionalWeakTable<GameItem, JobRevision> Jobs = new();
    private static GameItem activating;
    private static GenericConfirmationUIManager remoteConfirmation;

    internal static void Activate(GameItem item)
    {
        var previous = activating;
        activating = NativePlatform.IsAudited101Runtime &&
            (item.IsID("printer") || item.IsID("plant_dna_manipulator")) ? item : null;
        try { item.ActivateSlotItem(); }
        finally { activating = previous; }
    }

    // The audited native Yes callback first closes its captured panel, then
    // rechecks the job and executes the original machine-specific cancellation.
    private static MethodBase ConfirmMethod() =>
        ModReflect.Target("MachineHelper+<>c__DisplayClass37_1", "<SetupCancelAction>b__4", Type.EmptyTypes);

    [HarmonyPatch(typeof(GenericConfirmationUIManager), nameof(GenericConfirmationUIManager.OpenPanel))]
    private static class RemoteOpen
    {
        private static bool Prepare() => NativePlatform.IsAudited101Runtime;

        private static bool Prefix(GenericConfirmationUIManager __instance, string bodyText, string confirmText,
            string cancelText, Action onConfirm)
        {
            if (activating == null || NativeWorld.RemoteUiExecution is not NativeWorld world ||
                !Equals(onConfirm?.Method, ConfirmMethod()) || onConfirm.Target == null ||
                !ReferenceEquals(activating, ModReflect.Get<GameItem>(onConfirm.Target, "item"))) return true;
            var machine = activating;
            var job = Jobs.GetValue(machine, _ => new JobRevision());
            ulong revision = job.Value;
            world.OpenMachineCancellationChoice(machine, bodyText, confirmText, cancelText, () =>
            {
                if (job.Value != revision) return;
                var previous = remoteConfirmation;
                remoteConfirmation = __instance;
                try { onConfirm(); }
                finally { remoteConfirmation = previous; }
            });
            return false;
        }
    }

    [HarmonyPatch]
    private static class NativeYes
    {
        private static bool Prepare() => NativePlatform.IsAudited101Runtime;
        private static MethodBase TargetMethod() => ConfirmMethod();
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> source) =>
            NativeActorPersistence.ReplaceOne(source,
                AccessTools.Method(typeof(GenericConfirmationUIManager), nameof(GenericConfirmationUIManager.ClosePanel)),
                AccessTools.Method(typeof(NativeMachineCancel), nameof(CloseNativePanel)), "native machine cancellation panel");
    }

    private static void CloseNativePanel(GenericConfirmationUIManager panel)
    {
        if (!ReferenceEquals(panel, remoteConfirmation)) panel.ClosePanel();
    }

    [HarmonyPatch]
    private static class StartJob
    {
        private static bool Prepare() => NativePlatform.IsAudited101Runtime;
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(MachineProgressHelper), nameof(MachineProgressHelper.StartProgressTypeMachine),
                new[] { typeof(GameItem), typeof(GameItem) });
            yield return AccessTools.Method(typeof(MachineProgressHelper), nameof(MachineProgressHelper.StartProgressTypeMachine),
                new[] { typeof(GameItem), typeof(int) });
        }
        private static void Prefix(GameItem machine)
        {
            if (machine != null && Jobs.TryGetValue(machine, out var revision)) revision.Value++;
        }
    }
}
