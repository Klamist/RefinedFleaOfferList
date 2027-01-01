using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using Comfort.Common;
using EFT;
using EFT.UI.Ragfair;
using HarmonyLib;
using RefinedFleaListPlugin;
using SPTushonka.Reflection.Patching;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace RefinedFleaOfferList
{
    [BepInPlugin(PluginGuid, "Refined Flea Offer List", "1.3.0")]
    public class RefinedFleaListPlugin : BasePlugin
    {
        public const string PluginGuid = "ciallo.RefinedFleaOfferList";

        public static ConfigEntry<bool> Activation;
        public static ConfigEntry<bool> NoGP;
        public static ConfigEntry<bool> HideDis;
        public static ConfigEntry<int> PageCapacity;
        private static int OriginalPageCount = -1;
        public static ConfigEntry<bool> RetainFull;
        public static ConfigEntry<bool> RetainRub;
        public static ConfigEntry<int> SingleCount;
        public static ConfigEntry<bool> SingleVanilla;

        public override void Load()
        {
            Activation = Config.Bind("General", "Activate All", true,
                "Only show the cheapest of each item.\nWill force sorting by price from low to high.");
            NoGP = Config.Bind("General", "No GP Offers", false,
                "Remove all GP coin offers when browsing flea. Can't affect weapon build purchase.");
            HideDis = Config.Bind("General", "Hide Disabled Offers", false,
                "Remove all disabled offers on page, unless there has too few or only disabled offers");
            PageCapacity = Config.Bind("General", "Page Capacity", 300,
                "How many original offers to process in one flea page\n" +
                "Hidden orders still occupy the count, thus we need a big num to contain more items in one page.\n" +
                "Auto recover to original EFT value when deactivate.");

            RetainFull = Config.Bind("General", "Retain Full-condition Offer", false,
                "Retain cheapest full durability offer when browse >1 type of items\n" +
                "If you want only FullDura offers, use vanilla EFT flea filter.");
            RetainRub = Config.Bind("General", "Retain Ruble Offer", false,
                "Retain cheapest Ruble offer when browse >1 type of items\n" +
                "If you want only Ruble offers, use vanilla EFT flea filter.");

            SingleCount = Config.Bind("General", "Single Item Offers Quantity", 3,
                "When select one specific item, show the N cheapest offers.\n" +
                "Will *2 +2 if all items have no difference.");
            SingleVanilla = Config.Bind("General", "Vanilla Single Item Page", false,
                "When select one specific item, show all offers in original arrangement.");

            new Patch_OfferViewList_ManageOffers().Enable();
            new Patch_OfferViewList_HandleNodeSelection().Enable();
        }

        public static bool IsOfferUsable(Offer o, string profileId, Il2CppSystem.Collections.Generic.Dictionary<MongoID, Profile.TraderInfo> traders, int delaySinceOfferAdd)
        {
            if (o == null) return false;

            if (o.NotAvailable) return false;
            if (o.Expired) return false;
            if (o.TotalItemCount <= 0) return false;
            if (o.Locked) return false;
            if (o.LimitsReached) return false;

            if (o.User != null && !string.IsNullOrEmpty(profileId) && o.User.Id == profileId)
                return false;

            bool isTraderOffer = !o.NotAvailable && o.MemberType == EMemberCategory.Trader;
            if (isTraderOffer)
            {
                Profile.TraderInfo trader = null;
                if (traders != null && o.User != null)
                    traders.TryGetValue(o.User.Id, out trader);

                if (trader == null) return false;
                if (!trader.Available) return false;
                if (trader.LoyaltyLevel < o.LoyaltyLevel) return false;
            }
            else
            {
                var creationTime = DateTimeExtensions.UtcNow - o.StartTime;
                if (creationTime.TotalSeconds < delaySinceOfferAdd) return false;
            }

            return true;
        }

        private sealed class Patch_OfferViewList_ManageOffers : ModulePatch
        {
            public Patch_OfferViewList_ManageOffers() : base(PluginGuid) { }

            protected override MethodBase GetTargetMethod() =>
                AccessTools.DeclaredMethod(typeof(OfferViewList), nameof(OfferViewList.ManageOffers), new[] { typeof(OffersWithNodes) });

            [PatchPrefix]
            private static void Prefix(OfferViewList __instance)
            {
                var ragfair = __instance._ragfair;
                if (ragfair == null) return;

                int currentValue = ragfair.OffersPerPageCount;
                if (OriginalPageCount == -1)
                    OriginalPageCount = currentValue;

                ragfair.OffersPerPageCount = Activation.Value ? PageCapacity.Value : OriginalPageCount;
            }
        }

        private sealed class Patch_OfferViewList_HandleNodeSelection : ModulePatch
        {
            public Patch_OfferViewList_HandleNodeSelection() : base(PluginGuid) { }

            protected override MethodBase GetTargetMethod() =>
                AccessTools.DeclaredMethod(typeof(OfferViewList), nameof(OfferViewList.HandleNodeSelection), new[] { typeof(OffersData) });

            [PatchPostfix]
            private static void Postfix(OfferViewList __instance)
            {
                if (!Activation.Value) return;

                var viewType = __instance._viewListType;
                if (viewType != EViewListType.AllOffers && viewType != EViewListType.WishList) return;

                var ragfair = __instance._ragfair;
                if (ragfair == null) return;

                string profileId = __instance._profileId;
                var traders = __instance._traders;

                int delaySinceOfferAdd = 0;
                var globalConfiguration = Singleton<GlobalConfiguration>.Instance;
                if (globalConfiguration?.RagFair != null)
                    delaySinceOfferAdd = globalConfiguration.RagFair.delaySinceOfferAdd;

                Func<Offer, bool> usable = o => IsOfferUsable(o, profileId, traders, delaySinceOfferAdd);

                var allOffers = ragfair.Offers?.ToList() ?? new List<Offer>();
                if (allOffers.Count == 0) return;

                bool singleTemplate = allOffers.Select(o => o.Item.TemplateId).Distinct().Count() == 1;
                if (singleTemplate && SingleVanilla.Value) return;

                List<Offer> offers;
                if (!singleTemplate || HideDis.Value)
                    offers = allOffers.Where(usable).ToList();
                else
                    offers = allOffers;

                if (NoGP.Value)
                {
                    const string gpId = "5d235b4d86f7742e017bc88a";
                    offers = offers
                        .Where(o => o.Requirements == null || !o.Requirements.Any(r => r.TemplateId == gpId))
                        .ToList();
                }
                if (offers.Count == 0) return;

                int cheapestCount = singleTemplate ? SingleCount.Value : 1;

                var groupedByTemplate = allOffers.GroupBy(o => o.Item.TemplateId);
                foreach (var group in groupedByTemplate)
                {
                    if (group.Any(usable)) continue;

                    foreach (var blocked in group)
                    {
                        if (!offers.Any(f => f.Id == blocked.Id))
                            offers.Add(blocked);
                    }
                }

                if (singleTemplate)
                {
                    bool allSame = offers
                        .GroupBy(o =>
                        {
                            var parts = o.Item.GetAllVisibleItems()
                                              .Select(p => p.TemplateId.ToString())
                                              .OrderBy(id => id);
                            string buildSignature = string.Join("_", parts);
                            var (current, max) = GetItemState.Get(o.Item);
                            return $"{o.Item.TemplateId}_{buildSignature}_{current}_{max}";
                        })
                        .Count() == 1;

                    if (allSame) cheapestCount = cheapestCount * 2 + 2;
                }

                var filtered = offers
                    .GroupBy(o =>
                    {
                        var parts = o.Item.GetAllVisibleItems()
                                          .Select(p => p.TemplateId.ToString())
                                          .OrderBy(id => id);
                        string buildSignature = string.Join("_", parts);
                        return $"{o.Item.TemplateId}_{buildSignature}";
                    })
                    .SelectMany(g => g.OrderBy(o => o.SummaryCost).Take(cheapestCount))
                    .ToList();

                if (RetainRub.Value || singleTemplate)
                {
                    const string rubId = "5449016a4bdc2d6f028b456f";
                    var rubOffers = offers
                        .Where(o => o.Requirements != null &&
                                    o.Requirements.Any(r => r.TemplateId == rubId))
                        .OrderByDescending(usable)
                        .GroupBy(o => o.Item.TemplateId.ToString())
                        .Select(g => g.OrderBy(o => o.SummaryCost).FirstOrDefault())
                        .Where(o => o != null);

                    var existingIds = new HashSet<string>(filtered.Select(f => f.Id));
                    foreach (var rubOffer in rubOffers)
                    {
                        if (!existingIds.Contains(rubOffer.Id))
                        {
                            filtered.Add(rubOffer);
                            existingIds.Add(rubOffer.Id);
                        }
                    }
                }

                if (RetainFull.Value || singleTemplate)
                {
                    var existingIds = new HashSet<string>(filtered.Select(f => f.Id));
                    var offerStates = offers.Select(o =>
                    {
                        var (current, max) = GetItemState.Get(o.Item);
                        return new { Offer = o, Current = current, Max = max, Usable = usable(o) };
                    }).ToList();

                    var grouped = offerStates
                        .GroupBy(x => new
                        {
                            x.Offer.Item.TemplateId,
                            SubItems = string.Join(",", x.Offer.Item.GetAllVisibleItems()
                                .Select(i => i.TemplateId)
                                .OrderBy(id => id))
                        });

                    foreach (var group in grouped)
                    {
                        float maxCurrent = group.Max(x => x.Current);
                        var candidates = group.Where(x => x.Current == maxCurrent).ToList();
                        var usableCandidates = candidates.Where(x => x.Usable).ToList();

                        var bestOffer = (usableCandidates.Count > 0 ? usableCandidates : candidates)
                            .OrderBy(x => x.Offer.SummaryCost)
                            .Select(x => x.Offer)
                            .FirstOrDefault();

                        if (bestOffer != null && !existingIds.Contains(bestOffer.Id))
                        {
                            filtered.Add(bestOffer);
                            existingIds.Add(bestOffer.Id);
                        }

                        if (RetainRub.Value || singleTemplate)
                        {
                            const string rubId = "5449016a4bdc2d6f028b456f";
                            var rubCandidates = group
                                .Where(x => x.Current == maxCurrent &&
                                            x.Offer.Requirements != null &&
                                            x.Offer.Requirements.Any(r => r.TemplateId == rubId))
                                .ToList();
                            var usableRub = rubCandidates.Where(x => x.Usable).ToList();

                            var bestRubOffer = (usableRub.Count > 0 ? usableRub : rubCandidates)
                                .OrderBy(x => x.Offer.SummaryCost)
                                .Select(x => x.Offer)
                                .FirstOrDefault();

                            if (bestRubOffer != null && !existingIds.Contains(bestRubOffer.Id))
                            {
                                filtered.Add(bestRubOffer);
                                existingIds.Add(bestRubOffer.Id);
                            }
                        }
                    }
                }

                if (RetainRub.Value || RetainFull.Value || singleTemplate)
                    filtered = filtered.OrderBy(o => o.SummaryCost).ToList();

                ragfair.ClearOffers();
                foreach (var offer in filtered)
                    ragfair.Offers.Add(offer);
            }
        }
    }
}
