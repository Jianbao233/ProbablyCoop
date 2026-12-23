#if PROBABLY_COOP_ANDROID_HOST_PREVIEW
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
#endif
using UnityEngine;

namespace ProbablyCoop;

internal static class NativePlatform
{
    internal static bool IsAndroid => Application.platform == RuntimePlatform.Android;

    internal static bool SupportsHosting => !IsAndroid || AndroidActorRoutingReady;

    private static readonly System.Guid BetaActorMvid = new System.Guid("08d70b0d-4e1e-445b-925f-c588438dfaca");
    private static readonly System.Guid Rev4ActorMvid = new System.Guid("e3f29508-4345-4959-8823-cc6a2e414030");
    private static readonly System.Guid Rev5ActorMvid = new System.Guid("9b338c6b-82bc-46db-a458-3c72e76e2590");

    private const string Rev4Sha = "852E61F38879ACC4D642EB8AD348680D494F1E21152FDEDC9D66E24E049AD2DF";
    private const string Rev5Sha = "7736DA3FF7D3278D7EEA21E7205D1B19FEF173643C4F86CAD034C829B9997D6D";
    private static readonly System.Guid ActorMvid = typeof(PlayerStore).Module.ModuleVersionId;

    // IL2CPP reports the same module ID on the Rev13 and 101 ports. Match
    // the exact PC reference assembly exposed to mods, just as joining does.
    private static readonly System.Lazy<string> AndroidReference = new(ReadAndroidReference);
    private static string ReadAndroidReference()
    {
#if PROBABLY_COOP_ANDROID_HOST_PREVIEW
        if (ActorMvid == AndroidModule && IsAndroid)
        {
            try
            {
                using var stream = File.OpenRead(typeof(PlayerStore).Assembly.Location);
                using var sha = System.Security.Cryptography.SHA256.Create();
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
            }
            catch (Exception error)
            {
                Debug.LogWarning("[probably_coop] Android reference unavailable: " + error.GetType().Name);
            }
        }
#endif
        return null;
    }

    internal static bool IsBetaRev4 => ActorMvid == Rev4ActorMvid || AndroidReference.Value == Rev4Sha;
    private static readonly System.Guid Public102Mvid = new System.Guid("9a0cb393-3abf-4db7-8770-234a4933cd52");
    private const string Public102Sha = "EF911B18E4A8E918078A73750544035380C96FAF4BAC3D828C209FCCC89CDE59";
    internal static bool IsPublic102 => ActorMvid == Public102Mvid;
    internal static bool IsPublicRev5 => ActorMvid == Rev5ActorMvid || AndroidReference.Value == Rev5Sha;

    internal static string Audited101AssemblySha256 => IsPublic102 ? Public102Sha : IsPublicRev5 ? Rev5Sha : IsBetaRev4 ? Rev4Sha :
        "A9C1024E12FD1D37B8BFF7308564A613D15B5074943BEB1FB9355AA67ED9B2D6";

    internal static bool IsAudited101Runtime => MatchesAudited101Module(typeof(PlayerStore).Module);

    internal static bool MatchesAudited101Module(System.Reflection.Module module) =>
        module == typeof(PlayerStore).Module && (ActorMvid == BetaActorMvid || IsBetaRev4 || IsPublicRev5 || IsPublic102);

    internal static bool SupportsAuthorityContract => !IsAndroid || IsAuditedAndroidRuntime;

    internal static bool IsAuditedAndroidRuntime
    {
        get
        {
#if PROBABLY_COOP_ANDROID_HOST_PREVIEW
            return AndroidReference.Value is Rev5Sha or Rev4Sha or NativeActorFieldAccess.ExpectedAssemblySha256;
#else
            return false;
#endif
        }
    }

    internal static bool MatchesActorModule(System.Reflection.Module module, string expectedMvid) =>
        module.ModuleVersionId == new System.Guid(expectedMvid) ||
        (IsAuditedAndroidRuntime && module == typeof(PlayerStore).Module);

    internal static bool AndroidActorRoutingReady
    {
        get
        {
#if PROBABLY_COOP_ANDROID_HOST_PREVIEW
            return actorHooksReady;
#else
            return false;
#endif
        }
    }
    internal static bool AndroidCaptureReady
    {
        get
        {
#if PROBABLY_COOP_ANDROID_HOST_PREVIEW
            return NativeAndroidCaptureHooks.Ready;
#else
            return false;
#endif
        }
    }

#if PROBABLY_COOP_ANDROID_HOST_PREVIEW
    private static readonly Guid AndroidModule = new Guid("c527db7b-7747-9024-2c5d-bd301285a1ae");
    private static readonly MethodInfo Sentinel = AccessTools.Method(typeof(PlayerStore), nameof(PlayerStore.IsInstanceExist));
    private static readonly MethodInfo AfterSentinel = AccessTools.Method(typeof(NativePlatform), nameof(ObserveSentinel));
    private static Harmony authority;
    private static int requestedFrame;
    private static bool actorHooksReady, activationFailed, sentinelObserved;
    private static bool fieldsPrepared, carryPrepared, nightPrepared, sentinelPrepared;

    internal static void VerifyAuditedAndroidOperand(byte[] body, int offset, int token, bool write, string signature)
    {
        byte opcode = write ? (byte)0x7d : (byte)0x7b;
        if (body == null || offset < 0 || offset > body.Length - 5 || body[offset] != opcode ||
            BitConverter.ToInt32(body, offset + 1) != token)
            throw new InvalidDataException("Android actor operand changed: " + signature + " IL_" + offset.ToString("X4"));
    }

    // The Android port installs generated Harmony wrappers at its end-of-frame
    // batch boundary. Prepare them in the menu, before any cooperative store
    // can read or write a player's state.
    internal static bool PrepareAndroidHosting()
    {
        if (!IsAuditedAndroidRuntime || actorHooksReady || activationFailed) return false;
        try
        {
            if (authority == null)
            {
                authority = ModLoader.Mods.Single(mod => mod.Assembly == typeof(NativePlatform).Assembly &&
                    mod.Manifest?.ID == "probably_coop").HarmonyInstance
                    ?? throw new InvalidOperationException("Missing framework Harmony.");
                fieldsPrepared = true;
                NativeActorFieldAccess.Install(authority, store => NativeActorSession.Current?.Run.Resolve(store));
                carryPrepared = true;
                NativeActorCarryAccess.Install(authority, entry =>
                {
                    var carry = NativeActorSession.Current?.Carry;
                    return ReferenceEquals(entry, carry?.Source) ? carry : null;
                });
                nightPrepared = true;
                NativeActorNight.Install(authority);
                if (!NativeActorCarryQueries.HasPatchedContract())
                    throw new InvalidOperationException("Android actor backpack query patches did not install.");
                if (!NativeWorld.ForceFullCaptureCadence && !NativeWorld.HasEnabledCaptureWriters())
                    NativeAndroidCaptureHooks.Install(authority);
                sentinelPrepared = true;
                authority.Patch(Sentinel, postfix: new HarmonyMethod(AfterSentinel));
                requestedFrame = Time.frameCount;
            }
            if (Time.frameCount == requestedFrame) return true;
            sentinelObserved = false;
            Sentinel.Invoke(null, null);
            if (!sentinelObserved)
            {
                if (Time.frameCount - requestedFrame < 10) return true;
                throw new InvalidOperationException("The Android patch batch did not activate.");
            }
            authority.Unpatch(Sentinel, AfterSentinel);
            sentinelPrepared = false;
            NativeAndroidCaptureHooks.Verify(authority);
            actorHooksReady = true;
            Debug.Log("[probably_coop] Android actor hooks preloaded; IPv4 hosting available");
        }
        catch (Exception error)
        {
            activationFailed = true;
            ReleaseAndroidHosting();
            Debug.LogWarning("[probably_coop] Android actor hooks unavailable: " + error);
        }
        return false;
    }

    private static void ObserveSentinel() => sentinelObserved = true;

    internal static void ResetAndroidHosting()
    {
        ReleaseAndroidHosting();
        activationFailed = false;
    }

    private static void ReleaseAndroidHosting()
    {
        actorHooksReady = false;
        if (authority == null) return;
        NativeAndroidCaptureHooks.Uninstall(authority);
        if (sentinelPrepared) ReleaseHook(() => authority.Unpatch(Sentinel, AfterSentinel));
        if (nightPrepared) ReleaseHook(() => NativeActorNight.Uninstall(authority));
        if (carryPrepared) ReleaseHook(() => NativeActorCarryAccess.Uninstall(authority));
        if (fieldsPrepared) ReleaseHook(() => NativeActorFieldAccess.Uninstall(authority));
        sentinelPrepared = nightPrepared = carryPrepared = fieldsPrepared = false;
        authority = null;
    }

    private static void ReleaseHook(Action release)
    {
        try { release(); }
        catch (Exception error)
        {
            Debug.LogWarning("[probably_coop] Android hook cleanup failed: " + error);
        }
    }
#endif
}
