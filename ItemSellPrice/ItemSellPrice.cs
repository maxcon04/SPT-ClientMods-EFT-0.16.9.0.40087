using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using SPT.Reflection.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

using CurrencyUtil = GClass3130;

namespace IcyClawz.ItemSellPrice;

internal static class TraderClassExtensions
{
    private static ISession _Session;
    private static ISession Session
    {
        get
        {
            if (_Session is not null)
                return _Session;

            try
            {
                _Session = ClientAppUtils.GetMainApp()?.GetClientBackEndSession();
            }
            catch
            {
                _Session = null;
            }

            return _Session;
        }
    }

    private static readonly FieldInfo SupplyDataField =
        typeof(TraderClass).GetField("SupplyData_0", BindingFlags.Public | BindingFlags.Instance);

    public static SupplyData GetSupplyData(this TraderClass trader) =>
        SupplyDataField?.GetValue(trader) as SupplyData;

    public static void SetSupplyData(this TraderClass trader, SupplyData supplyData) =>
        SupplyDataField?.SetValue(trader, supplyData);

    public static async void UpdateSupplyData(this TraderClass trader)
    {
        if (trader is null || Session is null)
            return;

        try
        {
            Result<SupplyData> result = await Session.GetSupplyData(trader.Id);
            if (result.Succeed)
                trader.SetSupplyData(result.Value);
            else
                Debug.LogError("Failed to download supply data");
        }
        catch
        {
            // Ignore transient backend failures; the UI should still work without supply data.
        }
    }
}

internal static class ItemExtensions
{
    private static readonly Dictionary<string, string[]> DisplayNames = new()
    {
        ["ch"] = ["售价（{0}）", "无法出售给商人"],
        ["cz"] = ["Prodejní cena ({0})", "Nemůže být prodán obchodníkům"],
        ["en"] = ["Selling price ({0})", "Cannot be sold to traders"],
        ["es"] = ["Precio de venta ({0})", "No puede ser vendido a los vendedores"],
        ["es-mx"] = ["Precio de venta ({0})", "No puede ser vendido a comerciantes"],
        ["fr"] = ["Prix de vente ({0})", "Ne peut pas être vendu aux marchands"],
        ["ge"] = ["Verkaufspreis ({0})", "Kann nicht an Händler verkauft werden"],
        ["hu"] = ["Eladási ár ({0})", "Kereskedőknek nem adható el"],
        ["it"] = ["Prezzo di vendita ({0})", "Non vendibile ai mercanti"],
        ["jp"] = ["販売価格（{0}）", "トレーダーには販売できません"],
        ["kr"] = ["판매 가격 ({0})", "상인에게 판매 불가"],
        ["pl"] = ["Cena sprzedaży ({0})", "Nie można sprzedawać handlarzom"],
        ["po"] = ["Preço de venda ({0})", "Não pode ser vendido a comerciantes"],
        ["ru"] = ["Цена продажи ({0})", "Невозможно продать торговцам"],
        ["sk"] = ["Predajná cena ({0})", "Nedá sa predať obchodníkom"],
        ["tu"] = ["Satış fiyatı ({0})", "Tüccarlara satılamaz"],
    };

    private static ISession _Session;
    private static ISession Session
    {
        get
        {
            if (_Session is not null)
                return _Session;

            try
            {
                _Session = ClientAppUtils.GetMainApp()?.GetClientBackEndSession();
            }
            catch
            {
                _Session = null;
            }

            return _Session;
        }
    }

    public static void AddTraderOfferAttribute(this Item item)
    {
        if (item is null)
            return;

        if (item.Attributes is null)
            item.Attributes = [];

        if (item.Attributes.Any(attribute => attribute?.Name == EItemAttributeId.MoneySum.GetName()))
            return;

        ItemAttributeClass attribute = new(EItemAttributeId.MoneySum)
        {
            Name = EItemAttributeId.MoneySum.GetName(),
            DisplayNameFunc = () =>
            {
                try
                {
                    string language = Singleton<SharedGameSettingsClass>.Instance?.Game?.Settings?.Language?.GetValue();
                    if (string.IsNullOrEmpty(language) || !DisplayNames.ContainsKey(language))
                        language = "en";
                    TraderOffer offer = GetBestTraderOffer(item);
                    return offer is not null
                        ? string.Format(DisplayNames[language][0], offer.Name)
                        : DisplayNames[language][1];
                }
                catch
                {
                    return "";
                }
            },
            Base = () =>
            {
                try
                {
                    TraderOffer offer = GetBestTraderOffer(item);
                    return offer is not null ? offer.Price : 0.01f;
                }
                catch
                {
                    return 0.01f;
                }
            },
            StringValue = () =>
            {
                try
                {
                    TraderOffer offer = GetBestTraderOffer(item);
                    return offer is not null
                        ? $"{offer.Currency} {offer.Price}" + (offer.Count > 1 ? $" ({offer.Count})" : "")
                        : "";
                }
                catch
                {
                    return "";
                }
            },
            FullStringValue = () =>
            {
                try
                {
                    IEnumerable<TraderOffer> offers = GetAllTraderOffers(item);
                    return offers.Any()
                        ? string.Join(Environment.NewLine, offers.Select(offer => $"{offer.Name}: {offer.Currency} {offer.Price}"))
                        : "";
                }
                catch
                {
                    return "";
                }
            },
            DisplayType = () => EItemAttributeDisplayType.Compact,
        };
        item.Attributes = [attribute, .. item.Attributes];
    }

    private sealed class TraderOffer(string name, int price, string currency, double course, int count)
    {
        public string Name = name;
        public int Price = price;
        public string Currency = currency;
        public double Course = course;
        public int Count = count;
    }

    private static TraderOffer GetTraderOffer(Item item, TraderClass trader)
    {
        if (item is null || trader is null)
            return null;

        try
        {
            var price = trader.GetUserItemPrice(item);
            if (!price.HasValue)
                return null;

            double course = 1d;
            SupplyData supplyData = trader.GetSupplyData();
            if (supplyData?.CurrencyCourses is not null && supplyData.CurrencyCourses.TryGetValue(price.Value.CurrencyId.Value, out var currencyCourse))
                course = currencyCourse;

            return new(
                trader.LocalizedName,
                price.Value.Amount,
                CurrencyUtil.GetCurrencyCharById(price.Value.CurrencyId.Value),
                course,
                item.StackObjectsCount
            );
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<TraderOffer> GetAllTraderOffers(Item item)
    {
        if (item is null || Session?.Profile is null || Session?.Traders is null)
            return [];

        try
        {
            if (!Session.Profile.Examined(item))
                return [];
            if (item.Owner?.OwnerType is EOwnerType.RagFair or EOwnerType.Trader
                && (item.StackObjectsCount > 1 || item.UnlimitedCount))
            {
                item = item.CloneItem();
                item.StackObjectsCount = 1;
                item.UnlimitedCount = false;
            }
            return Session.Traders
                .Where(trader => trader is not null && !trader.Settings.AvailableInRaid)
                .Select(trader => GetTraderOffer(item, trader))
                .Where(offer => offer is not null)
                .OrderByDescending(offer => offer.Price * offer.Course);
        }
        catch
        {
            return [];
        }
    }

    private static TraderOffer GetBestTraderOffer(Item item) =>
        GetAllTraderOffers(item).FirstOrDefault();
}