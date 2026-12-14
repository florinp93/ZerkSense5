using System.Windows;
using System.Windows.Media;
using ZerkSense5.Games;

namespace ZerkSense5.UI;

static class StoreArt
{
    public static Geometry? Icon(StoreBrand brand) =>
        Application.Current?.TryFindResource(brand.IconKey) as Geometry ?? Application.Current?.TryFindResource("StoreIcon." + StoreKind.Other) as Geometry;
}

sealed record StoreFilter(StoreKind? Kind, string Name, Geometry? Icon, string Tip, bool Selected)
{
    public bool HasIcon => Icon != null;

    public static string Label(StoreKind kind, StoreBrand brand) => kind switch
    {
        StoreKind.Emulated => "Emulated",
        StoreKind.Other => "Other",
        _ => brand.Name,
    };
}
