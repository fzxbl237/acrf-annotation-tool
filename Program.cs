using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using AtomUI;
using AtomUI.Desktop.Controls;
using AtomUI.Desktop.Controls.Themes.AntDesign;
using AtomUI.DesignLanguages.AntDesign;
using AtomUI.Fonts.AlibabaSans;
using AtomUI.Localization;
using AtomUI.Theme;
using AcrfAnnotationTool.Services.Updates;

namespace AcrfAnnotationTool;

internal sealed class AcrfProjectFontCollection : FontCollectionBase
{
    private static readonly Uri CollectionKey = new("fonts:AcrfProjectFonts", UriKind.Absolute);

    public static FontFamily AnnotationFontFamily { get; } = new("fonts:AcrfProjectFonts#Arial Unicode MS");

    public override Uri Key => CollectionKey;

    public AcrfProjectFontCollection()
    {
        var fontPath = Path.Combine(AppContext.BaseDirectory, "Fonts", "ARIALUNI.TTF");
        if (!File.Exists(fontPath))
            throw new FileNotFoundException("The Chinese annotation font was not found.", fontPath);
        if (!TryAddFontSource(new Uri(fontPath)))
            throw new InvalidDataException($"Could not load the Chinese annotation font: {fontPath}");
    }
}

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (AcrfUpgradeRunner.IsUpgradeProcess(args))
        {
            return AcrfUpgradeRunner.RunUpgradeAsync().GetAwaiter().GetResult();
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithFontAlibabaSans()
            .UseAtomUI(builder =>
            {
                builder.UseLanguages(LanguageTags.ZhCN, [LanguageTags.En, LanguageTags.ZhCN]);
                builder.UseDesktopControls();
                builder.UseAntDesign(language => language.AddDesktopControls());
                builder.WithInitialTheme(ThemeSelection.Of<AntDesignLanguage>().WithTheme(AntDesignThemes.DaybreakBlue));
            })
            .WithInterFont()
            .LogToTrace();
    }
}
