using ProbablyCoop.Core;
using Steamworks;
using UnityEngine;

namespace ProbablyCoop;

internal static class CoopSettings
{
    private enum PingBinding { MiddleMouse, MouseButton4, MouseButton5, R, T, Disabled }
    private static ConfigEntry<PingBinding> pingBinding;
    private static ConfigEntry<string> pointerName;
    private static ConfigEntry<bool> syncNotices;
    private static ConfigEntry<bool> independentTravel;
    private static ConfigEntry<string> ipv4Host;
    private static ConfigEntry<bool> keepAwake, joinAlert, resumeCheck;
    private static string Loc(string key)=>ModHelper.GetLocalized("probably_coop",key);

    internal static void Register()
    {
        if(syncNotices!=null) return;
        var config=ModConfig.For("probably_coop");
        if (NativePlatform.IsAndroid)
        {
            keepAwake = config.Define("mobile_awake",true,"Co-op",()=>Loc("mobile_awake"),()=>Loc("mobile_awake_help"));
            joinAlert = config.Define("mobile_join_alert",true,"Co-op",()=>Loc("mobile_alert"),()=>Loc("mobile_alert_help"));
            resumeCheck = config.Define("mobile_resume_check",true,"Co-op",()=>Loc("mobile_check"),()=>Loc("mobile_check_help"));
        }
        syncNotices=config.Define("show_sync_notices",false,"Co-op",()=>Loc("settings_sync_notices"),
            ()=>Loc("settings_sync_notices_help"));
        pingBinding=config.DefineEnum("item_ping_binding",PingBinding.MiddleMouse,"Co-op",()=>Loc("settings_ping_binding"),
            ()=>Loc("settings_ping_binding_help"));
        pointerName=config.Define("pointer_name","","Co-op",()=>Loc("settings_pointer_name"),
            tooltip:()=>Loc("settings_pointer_name_help"));
        independentTravel=config.Define("independent_travel",false,"Co-op",()=>Loc("settings_independent_travel"),
            ()=>Loc("settings_independent_travel_help"));
        ipv4Host=config.Define("last_ipv4_host","","Co-op",()=>Loc("settings_ipv4_host"),
            tooltip:()=>Loc("settings_ipv4_host_help"));
    }

    internal static bool KeepAwake => keepAwake?.Value ?? true;
    internal static bool ShowJoinAlert => joinAlert?.Value ?? true;
    internal static bool CheckOnResume => resumeCheck?.Value ?? true;
    internal static bool ShowSyncNotices => syncNotices?.Value==true;
    internal static bool IndependentTravel => independentTravel?.Value==true;
    internal static string LastIpv4Host => ipv4Host?.Value ?? "";
    internal static void RememberIpv4Host(string value)
    {
        if (ipv4Host != null && ipv4Host.Value != value) ipv4Host.Set(value);
    }
    internal static void SetSyncNotices(bool value)=>syncNotices?.Set(value);
    internal static string PointerName
    {
        get
        {
            var configured=pointerName?.Value ?? "";
            if(!string.IsNullOrEmpty(configured)) return configured;
            try
            {
                if(SteamManager.Initialized) return PointerProfile.NormalizeName(SteamFriends.GetPersonaName());
            }
            catch { }
            return "";
        }
    }
    internal static void SetPointerName(string value)=>pointerName?.Set(PointerProfile.NormalizeName(value));
    internal static KeyCode ItemPingKey => pingBinding?.Value switch
    {
        PingBinding.MouseButton4=>KeyCode.Mouse3,
        PingBinding.MouseButton5=>KeyCode.Mouse4,
        PingBinding.R=>KeyCode.R,
        PingBinding.T=>KeyCode.T,
        PingBinding.Disabled=>KeyCode.None,
        _=>KeyCode.Mouse2
    };
}
