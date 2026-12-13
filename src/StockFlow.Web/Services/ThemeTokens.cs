using MudBlazor;

namespace StockFlow.Web.Services;

/// <summary>MudBlazor theme from the UI specification design tokens (light theme only).</summary>
public static class ThemeTokens
{
    public const string Primary = "#1F5FD1";
    public const string PrimaryHover = "#194FB0";
    public const string Background = "#F6F7F9";
    public const string Surface = "#FFFFFF";
    public const string Border = "#E2E5EA";
    public const string Text = "#1A1D23";
    public const string TextSecondary = "#5B6270";
    public const string Success = "#1E8E4E";
    public const string Warning = "#B76E00";
    public const string Danger = "#C62828";

    private static readonly string[] FontFamily = ["Inter", "system-ui", "-apple-system", "Segoe UI", "Roboto", "Helvetica Neue", "Arial", "sans-serif"];

    public static readonly MudTheme Theme = new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = Primary,
            PrimaryDarken = PrimaryHover,
            Background = Background,
            Surface = Surface,
            AppbarBackground = Surface,
            AppbarText = Text,
            DrawerBackground = Surface,
            DrawerText = Text,
            DrawerIcon = TextSecondary,
            TextPrimary = Text,
            TextSecondary = TextSecondary,
            LinesDefault = Border,
            LinesInputs = Border,
            TableLines = Border,
            Divider = Border,
            Success = Success,
            Warning = Warning,
            Error = Danger,
            ActionDefault = TextSecondary,
        },
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = "6px",
            AppbarHeight = "56px",
            DrawerWidthLeft = "240px",
            DrawerMiniWidthLeft = "64px",
        },
        Typography = new Typography
        {
            Default = new DefaultTypography { FontFamily = FontFamily, FontSize = "14px", FontWeight = "400", LineHeight = "1.43" },
            H4 = new H4Typography { FontFamily = FontFamily, FontSize = "24px", FontWeight = "600", LineHeight = "1.3" },
            H5 = new H5Typography { FontFamily = FontFamily, FontSize = "18px", FontWeight = "600", LineHeight = "1.35" },
            H6 = new H6Typography { FontFamily = FontFamily, FontSize = "16px", FontWeight = "600", LineHeight = "1.4" },
            Body1 = new Body1Typography { FontFamily = FontFamily, FontSize = "14px", FontWeight = "400", LineHeight = "1.43" },
            Body2 = new Body2Typography { FontFamily = FontFamily, FontSize = "13px", FontWeight = "400", LineHeight = "1.43" },
            Caption = new CaptionTypography { FontFamily = FontFamily, FontSize = "12px", FontWeight = "400", LineHeight = "1.4" },
            Button = new ButtonTypography { FontFamily = FontFamily, FontSize = "14px", FontWeight = "500", LineHeight = "1.75", TextTransform = "none" },
        },
    };
}
