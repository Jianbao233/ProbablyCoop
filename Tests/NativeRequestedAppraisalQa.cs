using System;
using System.Linq;
using ProbablyCoop.Core;
using UnityEngine;

namespace ProbablyCoop;

internal sealed partial class NativeBackgroundQa
{
    private const string GuildPromotion = AppraisalRankHelper.PROMOTION_CLIENT_ID;
    private const string GuildFixtureTool = "QA_GUILD_MAGNIFIER";
    private const string GuildFixtureOffer = "QA_GUILD_OFFER";
    private readonly bool requestedAppraisalQa =
        Environment.GetCommandLineArgs().Contains("--probably-coop-qa-appraisal-regression");
    private readonly bool guildPersistQa = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-appraisal-persist");
    private readonly bool guildRestoreQa = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-appraisal-restored");
    private const string GuildPromotionAck = "qa-guild-promotion.txt";
    private int guildGuestStep, guildCash, guildExpectedCash, guildPromotionCash, guildTestDay;
    private bool guildForecastChecked;
    private double guildNext, guildHostFinish;
    private double guildInitialProgress;
    private GameItem guildGuestOffer, guildTool;
    private GameItemElement guildOffer;

    private void TickRequestedAppraisalHost(RoomSelector room,double now)
    {
        var shop = PlayerStore.Instance;
        var session = NativeActorSession.Current;
        var manager = shop.storeClientManager;
        var id = shop.currentClientInstance?.GetClientBlueprint().identifier;
        if (guildRestoreQa)
        {
            if (stage != 0 || session is not { Hydrating: false }) return;
            int day = StoreStation.Instance.dayCounter;
            Require(CoopRun.VerifyCheckpoint(shop, day) && shop.appraiserLevel == AppraisalRankHelper.RANK_MASTER &&
                session.Run.Partner.appraiserLevel == AppraisalRankHelper.RANK_JUNIOR && HasOnlyGuildMasterCertificate(),
                "restored host lost the shared master level, original certificate or personal partner level");
            AppraisalRankHelper.HandlePromotionClient(manager);
            Require(manager.clientStack.All(c => c.identifier != GuildPromotion), "loading the master checkpoint queued another promotion");
            Record("PASS host restored appraisal rank", $"day={day} cash={shop.playerCash} shared=master partner=junior");
            ModHelper.WriteModDataFileText("probably_coop", "qa-room.txt", room.Code);
            stage = 1;
            return;
        }
        if (stage == 0)
        {
            NotebookUIManager.Instance.CloseUI();
            SeedAppraisalQa();
            guildTool = SeedFrontendItem("magnifier",GuildFixtureTool);
            guildTestDay = StoreStation.Instance.dayCounter;
            ModHelper.WriteModDataFileText("probably_coop", "qa-room.txt", room.Code);
            stage = 1;
        }
        CheckHostAppraisalQa();
        if (stage == 1 && AppraisalQaHostDone)
        {
            if (shop.storeState == PlayerStore.StoreState.MORNING)
            {
                if (shop.CanStartDay()) StoreShutterButton.Instance.OnClick();
                return;
            }
            Require(shop.storeState == PlayerStore.StoreState.OPEN, "appraisal needs the open shop");
            session.Run.Partner.appraiserLevel = AppraisalRankHelper.RANK_JUNIOR;
            session.Run.Partner.appraisalProgress = 0;
            AppraisalRankHelper.SetRank(AppraisalRankHelper.RANK_SENIOR);
            guildInitialProgress = AppraisalRankHelper.GetThreshold() -
                5 * Difficulty.Rules.appraisalProgressGainMultiplier;
            shop.appraisalProgress = guildInitialProgress;
            manager.clientStack.Clear();
            manager.AddNextClient(StoreClientListAppraisal.CreateAppraisal1());
            guildCash = shop.playerCash;
            stage = 2;
        }
        if (stage == 2 && id == "scavAppraisal")
        {
            var offers = EmporiumEntry.Instance.GetAllNonOwnedItem().Where(i => i.IsTag("APPRAISAL_ITEM")).ToArray();
            if (offers.Length < 2) return;
            Require(offers.Length == 2, "original appraisal request failed to produce its two items");
            guildOffer = (GameItemElement)offers[0];
            guildOffer.EnableTag(GuildFixtureOffer);
            guildExpectedCash = guildCash + AppraisalRankHelper.GetBaseFee() +
                RNG.CalculatePercentage(AppraisalHelper.GetCorrectBaseValue(guildOffer), AppraisalRankHelper.GetFeePercent(1));
            stage = 3;
        }
        if (stage == 3 && guildOffer.IsDestroyed())
        {
            Require(shop.playerCash == guildExpectedCash &&
                shop.appraisalProgress == AppraisalRankHelper.GetThreshold() &&
                shop.appraisalProgress > guildInitialProgress &&
                shop.appraisalPromotionDay == StoreStation.Instance.dayCounter + 1 &&
                session.Run.Partner.appraisalProgress == 0,
                "guest estimate did not pay the original senior fee once and schedule the shop's next promotion");
            Record("PASS bug-27-host","guest estimate retired the selected original offer and paid "+(guildExpectedCash-guildCash)+
                " credits once; progress and scheduled promotion belong to the shop");
            stage = 4;
        }
        if (stage == 4 && id != "scavAppraisal")
        {
            // Advance the due date for the fixture, then use the original scheduling
            // method and original customer dialogue without changing the game day.
            shop.appraisalPromotionDay = StoreStation.Instance.dayCounter;
            manager.clientStack.Clear();
            AppraisalRankHelper.HandlePromotionClient(manager);
            AppraisalRankHelper.HandlePromotionClient(manager);
            Require(manager.clientStack.Count(c => c.identifier == GuildPromotion) == 1,
                "ordinary senior promotion was missing or duplicated");
            guildPromotionCash = shop.playerCash - AppraisalRankHelper.GetPromotionCost(AppraisalRankHelper.RANK_MASTER);
            stage = 5;
        }
        if (stage == 5 && shop.appraiserLevel == AppraisalRankHelper.RANK_MASTER)
        {
            Require(shop.playerCash == guildPromotionCash && shop.appraisalPromotionDay == -1 &&
                session.Run.Partner.appraiserLevel == AppraisalRankHelper.RANK_JUNIOR &&
                EmporiumEntry.Instance.GetAllItems().Count(i => i.identifier == "cert4" && GeneralHelper.IsItemOwned(i)) == 1 &&
                EmporiumEntry.Instance.GetAllItems().All(i => AppraisalRankHelper.GetCertificateRank(i) is -1 or 3),
                "guest promotion did not replace the shared certificate with one master certificate at the original price");
            stage = 6;
        }
        if (stage == 6 && id != GuildPromotion)
        {
            for (int day = 0; day < 3; day++)
            {
                // Exercise both routes from old saves: an appointment that has
                // already been materialized and a postponed invitation still due.
                manager.clientStack.Add(StoreClientListAppraisal.CreatePromotionOffer());
                manager.clientStack.Add(StoreClientListStory.CreateStoryAppraisalBoard());
                shop.QueueFuturClient("appraisalBoardIntro2",0);
                shop.HandleFutureClientQueue();
                AppraisalRankHelper.HandlePromotionClient(manager);
                manager.AddNextClient(StoreClientListAppraisal.CreatePromotionOffer());
                Require(manager.clientStack.All(c => c.identifier is not (GuildPromotion or "appraisalBoardIntro" or "appraisalBoardIntro2")),
                    "stale association offer reached the master-rank queue");
            }
            Require(shop.appraiserLevel == AppraisalRankHelper.RANK_MASTER && shop.playerCash == guildPromotionCash,
                "stale offers changed the master rank or charged the shop again");
            guildForecastChecked = true;
            guildHostFinish = now + 8;
            Record("PASS bug-30-host","guest accepted senior-to-master once; master certificate and price verified; "+
                "three queue cycles rejected saved promotions and postponed association visits");
            stage = 7;
        }
        if (!guildForecastChecked) return;
        if (!guildPersistQa)
        {
            if (now >= guildHostFinish) Finish("PASS requested-appraisal host");
            return;
        }
        if (stage == 7)
        {
            if (ModHelper.ReadModDataFileText("probably_coop", GuildPromotionAck) != room.Code || shop.lockShutterButtonFlag != 0) return;
            Require(shop.CanEndDay(), "the completed association visit still blocks closing");
            appraisalQaControl.Destroy();
            guildTool.Destroy();
            StoreShutterButton.Instance.OnClick();
            stage = 8;
        }
        if (stage == 8 && room.Session?.Shop.View.Phase == ShopDay.Ready)
        {
            Require(shop.storeState == PlayerStore.StoreState.CLOSED, "the original shutter did not close after promotion");
            ClickSettlementBedroll();
            stage = 9;
        }
        if (stage == 9 && room.Session?.Shop.View.Phase == ShopDay.Saved)
        {
            CheckActorNightQa(guildTestDay);
            Require(CoopRun.VerifyCheckpoint(shop, guildTestDay + 1) && shop.appraiserLevel == AppraisalRankHelper.RANK_MASTER &&
                HasOnlyGuildMasterCertificate(), "the next day's checkpoint lost the master rank or certificate");
            Record("PASS host saved appraisal rank", $"day={guildTestDay + 1} cash={shop.playerCash} writes=1");
            // Keep both verified scenes available for the runner to collect before restarting.
            stage = 10;
        }
    }

    private static bool HasOnlyGuildMasterCertificate()
    {
        var certificates = EmporiumEntry.Instance.GetAllItems().Where(item => GeneralHelper.IsItemOwned(item) &&
            AppraisalRankHelper.GetCertificateRank(item) >= 0).ToArray();
        return certificates.Length == 1 && certificates[0].identifier == "cert4";
    }

    private bool TickRequestedAppraisalGuest(ReplicaLink link,double now)
    {
        if (now < guildNext) return false;
        var world = NativeWorld.Guest;
        var shop = PlayerStore.Instance;
        var dialogue = DialogUIManager.Instance;
        var id = shop.currentClientInstance?.GetClientBlueprint().identifier;
        var counter = EmporiumEntry.Instance;
        if (guildRestoreQa)
        {
            if (guildGuestStep != 0 || world.HasPendingWork || world.RemoteHostActor == null) return false;
            Require(world.RemoteHostActor.appraiserLevel == AppraisalRankHelper.RANK_MASTER &&
                AppraisalRankHelper.GetRank() == AppraisalRankHelper.RANK_JUNIOR && HasOnlyGuildMasterCertificate() &&
                shop.saveSlotId < 0 && world.AuditProjection(out _), "restored guest lost the master certificate or personal junior level");
            Record("PASS guest restored appraisal rank", $"day={StoreStation.Instance.dayCounter} cash={shop.playerCash} shared=master partner=junior");
            guildGuestStep++;
            return false;
        }
        if (guildGuestStep == 0)
        {
            NotebookUIManager.Instance.CloseUI();
            if (!RunGuestAppraisalQa(link,now)) return false;
            Record("PASS bug-09","original certificate and already-open category panels synchronized in both directions");
            guildGuestStep++;
        }
        if (QaWaiting(link)) return false;
        if (guildGuestStep == 5 && id == "scavAppraisal")
        {
            if (world.HasDialogue) dialogue.OnAdvancePressed();
            else UnityEngine.Object.FindObjectOfType<StoreDismissButton>().OnClick();
            guildNext = now + 0.35;
            return false;
        }
        if (guildGuestStep is 1 or 5)
        {
            if (shop.storeState != PlayerStore.StoreState.OPEN || id != null || world.QueuedClients == 0) return false;
            if (guildGuestStep == 5 && world.RemoteHostActor?.appraisalPromotionDay != StoreStation.Instance.dayCounter)
                return false;
            UnityEngine.Object.FindObjectOfType<StoreBell>().OnClick();
            guildNext = now + 0.3;
            guildGuestStep++;
            return false;
        }
        if (guildGuestStep == 2)
        {
            if (id == null) { guildGuestStep = 1; return false; }
            if (id != "scavAppraisal" || world.PendingMainDialogue) return false;
            if (world.HasDialogue) { dialogue.OnAdvancePressed(); guildNext = now + 0.3; return false; }
            guildGuestOffer = counter.GetAllNonOwnedItem().FirstOrDefault(i => i.IsTag(GuildFixtureOffer));
            if (guildGuestOffer == null) return false;
            var slot = counter.backInvinvElement.TryFindOneValidInventorySlot(guildGuestOffer);
            Require(slot?.IsValid() == true,"original appraisal target does not fit the guest inspection counter");
            ReleaseAtNativeSlot((GameItemElement)guildGuestOffer,slot);
            guildGuestStep++;
            return false;
        }
        if (guildGuestStep == 3)
        {
            if (guildGuestOffer.parentInventory != counter.backInvinvElement) return false;
            var tool = FrontendItem(GuildFixtureTool);
            ItemSelectHandler.current.TrySelectItem(tool);
            // The selected tool asks the host for native target eligibility.
            if (!tool.MayTarget(guildGuestOffer) || !tool.CanTarget(guildGuestOffer)) return false;
            OriginalScannerTarget(tool,guildGuestOffer);
            var inspector = InspectionUIManager.Instance;
            Require(inspector.panel.activeSelf && inspector.appraisalPanel.activeSelf &&
                ReferenceEquals(inspector.currentInspectingItem,guildGuestOffer),"guest magnifier did not open the native estimate panel");
            int value = AppraisalHelper.GetCorrectBaseValue(guildGuestOffer);
            guildExpectedCash = shop.playerCash + AppraisalRankHelper.GetRankData(AppraisalRankHelper.RANK_SENIOR).baseFee +
                RNG.CalculatePercentage(value,AppraisalRankHelper.GetRankData(AppraisalRankHelper.RANK_SENIOR).feePercent[0]);
            inspector.StartEditingAppraisalField();
            inspector.apprisalServiceInputField.text = value.ToString();
            inspector.FinishEditingAppraisalField();
            NativeOffscreenCapture.Capture("qa-requested-appraisal-estimate");
            inspector.OnAppraisalServiceEstimated();
            Require(QaWaiting(link),"guest native estimate button did not submit a request");
            guildGuestStep++;
            return false;
        }
        if (guildGuestStep == 4)
        {
            if (guildGuestOffer.parentInventory != null || shop.playerCash != guildExpectedCash) return false;
            Record("PASS bug-27-guest","original slot placement, magnifier, estimate and exact fee visible on the guest");
            guildGuestStep++;
            return false;
        }
        if (guildGuestStep == 6)
        {
            if (id == null) { guildGuestStep = 5; return false; }
            if (id != GuildPromotion || world.PendingMainDialogue) return false;
            if (dialogue.dialogChoiceBubbles[0].gameObject.activeSelf && dialogue.dialogChoiceBubbles[0].IsInteractable())
            {
                dialogue.SelectChoice(0);
                guildGuestStep++;
            }
            else if (world.HasDialogue) dialogue.OnAdvancePressed();
            guildNext = now + 0.35;
            return false;
        }
        if (guildGuestStep == 7)
        {
            if (world.HasDialogue) { dialogue.OnAdvancePressed(); guildNext = now + 0.35; return false; }
            if (id != null || world.RemoteHostActor?.appraiserLevel != AppraisalRankHelper.RANK_MASTER) return false;
            Require(counter.GetAllItems().Count(i => i.identifier == "cert4" && GeneralHelper.IsItemOwned(i)) == 1 &&
                AppraisalRankHelper.GetRank() == AppraisalRankHelper.RANK_JUNIOR,"master certificate/rank or guest personal state diverged");
            Record("PASS bug-30-guest","accepted the original choice from a junior partner; received the store's master certificate");
            if (guildPersistQa)
            {
                guildTestDay = StoreStation.Instance.dayCounter;
                guildGuestStep++;
                return false;
            }
            return true;
        }
        if (guildGuestStep == 8 && world.MorningReportDay == guildTestDay + 1 && !world.HasPendingWork)
        {
            Require(world.RemoteHostActor?.appraiserLevel == AppraisalRankHelper.RANK_MASTER &&
                AppraisalRankHelper.GetRank() == AppraisalRankHelper.RANK_JUNIOR && HasOnlyGuildMasterCertificate() && shop.saveSlotId < 0,
                "next day guest lost the shared master qualification or personal junior level");
            Record("PASS guest saved appraisal rank", $"day={guildTestDay + 1} cash={shop.playerCash}");
            guildGuestStep++;
            return false;
        }
        return false;
    }
}
