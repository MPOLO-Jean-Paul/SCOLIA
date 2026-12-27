using System.Text.RegularExpressions;
using System.Xml.Linq;
using Scolia.Bureau.ViewModels;
using Xunit;

namespace Scolia.Bureau.Tests;

/// <summary>
/// Pages d'accès (connexion, session protégée, récupération, premier serveur) au modèle sobre des comptes
/// Microsoft et Google : fond clair du thème, champs blancs à filet fin, un seul bouton bleu plein, liens bleus,
/// peu de texte. Les couleurs suivent le thème (aucune teinte cobalt figée) et les commandes de sécurité restent.
/// </summary>
public sealed class ProfessionalAccessPagesTests
{
    private static string Source(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Scolia.sln")))
            dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("Scolia.sln introuvable."),
            "src", "Scolia.Bureau", relative);
    }

    private static XElement[] Elements(string path) => XDocument.Load(Source(path)).Descendants().ToArray();

    private static string? Attr(XElement node, string key) =>
        node.Attributes().FirstOrDefault(a => a.Name.LocalName == key)?.Value;

    private static XElement Named(XElement[] nodes, string name) =>
        Assert.Single(nodes, e => Attr(e, "Name") == name);

    private static XElement StyleOf(XElement[] nodes, string selector) =>
        Assert.Single(nodes, e => e.Name.LocalName == "Style" && Attr(e, "Selector") == selector);

    private static string? Setting(XElement style, string property) =>
        style.Elements().FirstOrDefault(s => s.Name.LocalName == "Setter" && Attr(s, "Property") == property)
            ?.Attribute("Value")?.Value;

    /// <summary>Partie des pages actuellement rendue (le style commun au téléphone et à l'ordinateur).</summary>
    private static XElement[] Rendered(string view, string root) =>
        Named(Elements("Views/" + view), root).DescendantsAndSelf().ToArray();

    [Theory]
    [InlineData("LoginView.axaml", "IosLoginThemeScope")]
    [InlineData("LockScreenView.axaml", "IosLockScroll")]
    [InlineData("ConnectionView.axaml", "IosConnectionThemeScope")]
    public void Les_pages_d_acces_n_ont_plus_de_couleur_cobalt_figee(string view, string root)
    {
        var xml = string.Concat(Rendered(view, root).Select(e => e.ToString(SaveOptions.DisableFormatting)));
        // Plus de fond dégradé bleu, de champ #1845B1 ni de texte blanc imposé : seul le thème décide.
        foreach (var color in new[] { "#1845B1", "#5682EA", "#315DC6", "#E4EEFF", "#E1EAFF" })
            Assert.DoesNotContain(color, xml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("LinearGradientBrush", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void Le_jumelage_existant_ne_force_plus_de_texte_blanc_sur_fond_clair()
    {
        var nodes = Elements("Views/ConnectionView.axaml");
        Assert.DoesNotContain(nodes, e => Attr(e, "Selector") is "Grid.desktopconnect TextBlock" or "Grid.desktopconnect TextBlock.muted");
        var expander = StyleOf(nodes, "Grid.desktopconnect Expander");
        Assert.Equal("{DynamicResource TextBrush}", Setting(expander, "Foreground"));
        Assert.Equal("{DynamicResource SurfaceBrush}", Setting(expander, "Background"));
        Assert.Equal("{DynamicResource OnAccentBrush}", Setting(StyleOf(nodes, "Grid.desktopconnect Button.authprimary TextBlock"), "Foreground"));
        Assert.Equal("{DynamicResource MutedBrush}", Setting(StyleOf(nodes, "Grid.desktopconnect Button.authprimary:disabled TextBlock"), "Foreground"));
        Assert.Equal("{DynamicResource AccentBrush}", Setting(StyleOf(nodes, "Grid.desktopconnect Button.authsecondary TextBlock"), "Foreground"));
        Assert.Equal("{DynamicResource AccentBrush}", Setting(StyleOf(nodes, "Grid.desktopconnect Button.authlink TextBlock"), "Foreground"));
        Assert.Equal("{DynamicResource OnAccentBrush}", Setting(StyleOf(nodes, "Grid.desktopconnect Button.authprimary mi|MaterialIcon"), "Foreground"));
        var compact = Elements("Views/Phone/ConnectionCompactView.axaml");
        Assert.Equal("{DynamicResource OnAccentBrush}", Setting(StyleOf(compact, "Button.connectmain TextBlock"), "Foreground"));
        Assert.Equal("{DynamicResource MutedBrush}", Setting(StyleOf(compact, "Button.connectmain:disabled TextBlock"), "Foreground"));
        Assert.Equal("{DynamicResource AccentBrush}", Setting(StyleOf(compact, "Button.connectsecondary TextBlock"), "Foreground"));
        var auth = Elements("Themes/Auth.axaml");
        Assert.Equal("{DynamicResource TextBrush}", Setting(StyleOf(auth, "TextBlock.authtitle"), "Foreground"));
        Assert.Equal("{DynamicResource MutedBrush}", Setting(StyleOf(auth, "TextBlock.authsubtitle"), "Foreground"));
        foreach (var name in new[] { "IosQrOptions", "IosNearbyServers", "IosWifiOptions" })
            Assert.False(string.IsNullOrWhiteSpace(Attr(Named(nodes, name), "Header")));
    }

    [Fact]
    public void Le_style_commun_suit_le_theme_et_adapte_la_carte_au_format()
    {
        var nodes = Elements("Themes/Auth.axaml");
        var field = StyleOf(nodes, "TextBox.authfield");
        Assert.Equal("{DynamicResource FieldBrush}", Setting(field, "Background"));
        Assert.Equal("{DynamicResource TextBrush}", Setting(field, "Foreground"));
        Assert.Equal("{DynamicResource FieldLineBrush}", Setting(field, "BorderBrush"));
        Assert.Equal("{DynamicResource AccentBrush}", Setting(field, "CaretBrush"));
        Assert.Equal("48", Setting(field, "MinHeight"));
        // Focus bleu : le filet devient l'accent, la hauteur ne change pas.
        var focus = StyleOf(nodes, "TextBox.authfield:focus /template/ Border#PART_BorderElement");
        Assert.Equal("{DynamicResource AccentBrush}", Setting(focus, "BorderBrush"));

        var primary = StyleOf(nodes, "Button.authprimary");
        Assert.Equal("{DynamicResource AccentBrush}", Setting(primary, "Background"));
        Assert.Equal("{DynamicResource OnAccentBrush}", Setting(primary, "Foreground"));
        // Désactivé : surface neutre et texte atténué, jamais blanc sur bleu pâle illisible.
        var disabled = StyleOf(nodes, "Button.authprimary:disabled /template/ ContentPresenter");
        Assert.Equal("{DynamicResource NeutralSoftBrush}", Setting(disabled, "Background"));
        Assert.Equal("{DynamicResource MutedBrush}", Setting(disabled, "Foreground"));
        Assert.Equal("{DynamicResource AccentBrush}", Setting(StyleOf(nodes, "Button.authlink"), "Foreground"));

        // Téléphone : aucun cadre ; grand écran : carte blanche à filet fin.
        Assert.Equal("Transparent", Setting(StyleOf(nodes, "Border.authcard"), "Background"));
        var wide = StyleOf(nodes, "ScrollViewer.wide Border.authcard");
        Assert.Equal("{DynamicResource SurfaceBrush}", Setting(wide, "Background"));
        Assert.Equal("1", Setting(wide, "BorderThickness"));
        Assert.Equal("False", Setting(StyleOf(nodes, "Border.authrail"), "IsVisible"));
        Assert.Equal("True", Setting(StyleOf(nodes, "ScrollViewer.wide Border.authrail"), "IsVisible"));
        Assert.Equal("{DynamicResource LineBrush}", Setting(wide, "BorderBrush"));
        Assert.Equal("440", Setting(StyleOf(nodes, "StackPanel.authbody"), "MaxWidth"));

        // Petites hauteurs (clavier ouvert) : l'ornement disparaît, les champs restent tactiles.
        Assert.Equal("False", Setting(StyleOf(nodes, "ScrollViewer.micro Border.authlogo"), "IsVisible"));
        Assert.Equal("False", Setting(StyleOf(nodes, "ScrollViewer.micro Grid.authavatar"), "IsVisible"));
        Assert.Equal("44", Setting(StyleOf(nodes, "ScrollViewer.micro TextBox.authfield"), "MinHeight"));

        var app = File.ReadAllText(Source("App.axaml"));
        Assert.Contains("avares://SCOLIA/Themes/Auth.axaml", app, StringComparison.Ordinal);
    }

    [Fact]
    public void Les_ecrans_avant_connexion_partagent_une_composition_Fluent_adaptative()
    {
        foreach (var (view, root) in new[] { ("LoginView.axaml", "IosLoginThemeScope"), ("ConnectionView.axaml", "IosConnectionThemeScope") })
        {
            var nodes = Rendered(view, root);
            var layout = Assert.Single(nodes, e => Attr(e, "Classes") == "authworkspace");
            Assert.Equal("*,Auto", Attr(layout, "ColumnDefinitions"));
            Assert.Contains(layout.Descendants(), e => Attr(e, "Classes") == "authrail");
        }
        var login = Rendered("LoginView.axaml", "IosLoginThemeScope");
        foreach (var name in new[] { "IosUserNameBox", "IosPasswordBox", "IosNewPasswordBox", "IosConfirmPasswordBox", "IosRecoveryCodeBox" })
            Assert.Contains("withicon", Attr(Named(login, name), "Classes"), StringComparison.Ordinal);
        Assert.Contains(login, e => Attr(e, "Classes") == "authinputicon");
        var startup = Named(Elements("Views/MainView.axaml"), "OpeningHost");
        Assert.DoesNotContain(startup.Descendants(), e => e.Name.LocalName == "LinearGradientBrush");
        Assert.Contains(startup.Descendants(), e => Attr(e, "Background") == "{DynamicResource BgBrush}");
    }

    [Fact]
    public void La_configuration_garde_ses_six_profils_et_les_commandes_sur_les_deux_formats()
    {
        foreach (var view in new[] { "Views/SetupView.axaml", "Views/Phone/SetupView.axaml" })
        {
            var nodes = Elements(view);
            var profiles = nodes.Where(e => Attr(e, "Classes") == "profileChoice").ToArray();
            Assert.Equal(6, profiles.Length);
            Assert.Equal(6, profiles.Select(e => Attr(e, "CommandParameter")).Distinct().Count());
            foreach (var profile in profiles)
            {
                Assert.Equal("{Binding SelectInstitution}", Attr(profile, "Command"));
                // Une vignette colorée, un pictogramme et un chevron ; pas de pastilles imbriquées.
                Assert.Single(profile.Descendants(), e => e.Name.LocalName == "Border" &&
                    Attr(e, "Background")?.StartsWith("{DynamicResource Tone", StringComparison.Ordinal) == true);
                Assert.Single(profile.Descendants(), e => e.Name.LocalName is "PathIcon" or "MaterialIcon" &&
                    Attr(e, "Foreground")?.StartsWith("{DynamicResource Tone", StringComparison.Ordinal) == true);
                Assert.Single(profile.Descendants(), e => Attr(e, "Data") == "{x:Static infra:HomeGlyphs.Chevron}");
                Assert.DoesNotContain(profile.Descendants(), e => e.Name.LocalName == "Ellipse");
                Assert.False(string.IsNullOrWhiteSpace(Attr(profile, "AutomationProperties.Name")));
                Assert.All(profile.Descendants().Where(e => e.Name.LocalName == "TextBlock"),
                    e => Assert.Equal("Wrap", Attr(e, "TextWrapping")));
            }
            foreach (var command in new[] { "JoinExisting", "Back", "Next", "Finish" })
                Assert.Contains(nodes, e => Attr(e, "Command") == "{Binding " + command + "}");
        }
        var desktop = Elements("Views/SetupView.axaml");
        Assert.Equal("3", Attr(Named(desktop, "SetupProfiles"), "Columns"));
        Assert.Equal("96", Setting(StyleOf(desktop, "Button.setupentry"), "Height"));
    }

    [Fact]
    public void La_connexion_est_courte_et_garde_ses_commandes()
    {
        var nodes = Rendered("LoginView.axaml", "IosLoginThemeScope");
        foreach (var name in new[] { "IosLoginScroll", "IosLoginCard", "IosSchoolHeading", "IosAccountAvatar",
                     "IosUserNameBox", "IosPasswordBox", "IosLoginSubmitButton", "IosRecoveryBiometricRow",
                     "IosForgotPasswordLink", "IosFingerprintSignIn", "IosNewPasswordBox", "IosConfirmPasswordBox",
                     "IosRecoveryCodeBox", "IosMobileActions", "IosLoginMore", "IosLoginMoreContent" })
            Named(nodes, name);
        foreach (var box in new[] { "IosPasswordBox", "IosNewPasswordBox", "IosConfirmPasswordBox", "IosRecoveryCodeBox" })
        {
            var field = Named(nodes, box);
            Assert.Equal("•", Attr(field, "PasswordChar"));
            Assert.Contains(field.Attributes(), a => a.Name.LocalName.EndsWith("IsSensitive", StringComparison.Ordinal) && a.Value == "True");
            Assert.Contains("authfield", Attr(field, "Classes"), StringComparison.Ordinal);
        }
        // Un titre court, aucun paragraphe d'introduction, aucun libellé en capitales.
        Assert.Contains(nodes, e => Attr(e, "Text") == "{Binding PageTitle}");
        Assert.DoesNotContain(nodes, e => Attr(e, "Text") is { Length: > 3 } t && !t.StartsWith('{') && t == t.ToUpperInvariant() && t.Any(char.IsLetter));
        // Pas de « Revenir à la session » empilé sur la récupération ; le retour est un lien sous le formulaire.
        var resume = Assert.Single(nodes, e => e.Name.LocalName == "Button" && Attr(e, "Command") == "{Binding Resume}");
        Assert.Equal("{Binding !RecoveryOpen}", Attr(resume.Parent!, "IsVisible"));
        Assert.DoesNotContain(nodes, e => Attr(e, "Name") == "IosRecoveryAvatar");
        foreach (var command in new[] { "{Binding Submit}", "{Binding ToggleRecoveryHelp}", "{Binding SignInWithBiometrics}",
                     "{Binding RecoverWithCode}", "{Binding RecoverWithBiometrics}", "{Binding ChangeAccount}",
                     "{Binding ChangeServer}", "{Binding ForgetSelectedAccount}", "{Binding ForgetLinkedServer}",
                     "{Binding DisableBiometrics}" })
            Assert.Contains(nodes, e => e.Name.LocalName == "Button" && Attr(e, "Command") == command);
        // Les options rares sont repliées : un seul lien direct sous le formulaire.
        var more = Named(nodes, "IosLoginMoreContent");
        Assert.Equal("{Binding IsChecked, ElementName=IosLoginMore}", Attr(more, "IsVisible"));
        Assert.Contains(more.Descendants(), e => Attr(e, "Command") == "{Binding ChangeServer}");

        var code = File.ReadAllText(Source("Views/LoginView.axaml.cs"));
        Assert.Contains("AuthLayout.Track(IosLoginScroll)", code, StringComparison.Ordinal);
    }

    [Fact]
    public void La_session_protegee_montre_le_compte_puis_le_champ()
    {
        var nodes = Rendered("LockScreenView.axaml", "IosLockScroll");
        var code = Named(nodes, "IosLockCode");
        Assert.Equal("•", Attr(code, "PasswordChar"));
        Assert.Contains("authfield", Attr(code, "Classes"), StringComparison.Ordinal);
        Assert.Contains(nodes, e => e.Name.LocalName == "Grid" && Attr(e, "Classes") == "authavatar");
        Assert.Contains(nodes, e => Attr(e, "Classes") == "badge locked");
        foreach (var command in new[] { "{Binding Unlock}", "{Binding UnlockWithBiometrics}", "{Binding UnlockWithDevice}",
                     "{Binding ForgotCode}", "{Binding SwitchAccount}", "{Binding ToggleCode}" })
            Assert.Contains(nodes, e => e.Name.LocalName == "Button" && Attr(e, "Command") == command);
        // Ni grand titre « Session protégée » ni horloge : l'avatar et le nom suffisent ; la marque est en bas.
        Assert.DoesNotContain(nodes, e => Attr(e, "Text") == "Session protégée");
        Assert.DoesNotContain(nodes, e => Attr(e, "Text") == "{Binding Time}");
        Assert.Contains(nodes, e => Attr(e, "Classes") == "authbrand");
    }

    [Fact]
    public void Le_premier_ecran_met_le_QR_en_avant_et_replie_le_reste()
    {
        var nodes = Rendered("ConnectionView.axaml", "IosConnectionThemeScope");
        var primary = Assert.Single(nodes, e => e.Name.LocalName == "Button" && Attr(e, "Classes") == "authprimary");
        Assert.Equal("{Binding ScanCode}", Attr(primary, "Command"));
        foreach (var name in new[] { "IosQrOptions", "IosNearbyServers", "IosWifiOptions" })
            Assert.Equal("False", Attr(Named(nodes, name), "IsExpanded"));
        foreach (var command in new[] { "{Binding ImportQrImage}", "{Binding JoinInternet}", "{Binding Search}",
                     "{Binding ConnectAddress}", "{Binding UseThisComputer}", "{Binding Back}" })
            Assert.Contains(nodes, e => e.Name.LocalName == "Button" && Attr(e, "Command") == command);
    }

    [Fact]
    public void Le_jumelage_Android_suit_le_theme_clair()
    {
        var nodes = Elements("Views/Phone/ConnectionCompactView.axaml");
        var xml = File.ReadAllText(Source("Views/Phone/ConnectionCompactView.axaml"));
        Assert.DoesNotMatch(new Regex("#[0-9A-Fa-f]{6}"), xml);
        Assert.Equal("{DynamicResource PhoneBgBrush}", Attr(Named(nodes, "CompactRoot"), "Background"));
        var field = StyleOf(nodes, "TextBox.connectfield");
        Assert.Equal("{DynamicResource FieldBrush}", Setting(field, "Background"));
        Assert.Equal("{DynamicResource TextBrush}", Setting(field, "Foreground"));
        Assert.Equal("{DynamicResource AccentBrush}", Setting(StyleOf(nodes, "Button.connectmain"), "Background"));
        // Les commandes de jumelage restent toutes présentes, sur des pages courtes sans défilement.
        Assert.DoesNotContain(nodes, e => e.Name.LocalName == "ScrollViewer");
        foreach (var command in new[] { "{Binding ScanCode}", "{Binding ImportQrImage}", "{Binding JoinInternet}",
                     "{Binding Search}", "{Binding ConnectAddress}", "{Binding UseThisComputer}" })
            Assert.Contains(nodes, e => e.Name.LocalName == "Button" && Attr(e, "Command") == command);
    }

    [Fact]
    public void La_recuperation_tient_en_une_ligne_et_change_de_titre()
    {
        using var api = new Scolia.Bureau.Api.ScoliaClient(new Uri("http://localhost:5080/"));
        var login = new LoginViewModel(api);
        Assert.Equal("Connexion", login.PageTitle);
        Assert.DoesNotContain(". ", login.RecoveryInstructions, StringComparison.Ordinal);
        Assert.Contains("empreinte", login.RecoveryInstructions, StringComparison.Ordinal);
        Assert.True(login.RecoveryInstructions.Length < 80);
        login.ToggleRecoveryHelp.Execute(null);
        Assert.True(login.RecoveryOpen);
        Assert.Equal("Nouveau mot de passe", login.PageTitle);
    }

    [Fact]
    public void Le_telephone_navigue_sans_attendre_les_animations()
    {
        // Une seule page animée et déjà lisible dès le début du fondu.
        var frame = File.ReadAllText(Source("Views/PhoneFrame.axaml.cs"));
        Assert.Contains("lightweight: true", frame, StringComparison.Ordinal);
        Assert.Contains("Math.Clamp(150 * shell.Prefs.SpeedFactor, 110, 190)", frame, StringComparison.Ordinal);
        Assert.Contains("initialOpacity: 0.92", frame, StringComparison.Ordinal);
        var desktop = File.ReadAllText(Source("Views/MainView.axaml.cs"));
        Assert.Contains("200 * prefs.SpeedFactor, 140, 280", desktop, StringComparison.Ordinal);
        Assert.Contains("Platform.IsMobile || Shell?.Phone == true ? 0 : 6, lightweight: true", desktop, StringComparison.Ordinal);
        Assert.Contains("CenteredDialogPresenter.PageTransition = prefs.EffectiveAnimations", desktop, StringComparison.Ordinal);
        Assert.Contains("FullDialogPresenter.PageTransition = prefs.EffectiveAnimations", desktop, StringComparison.Ordinal);
        Assert.Contains("prefs.EffectiveAnimations && prefs.PageTransitions", desktop, StringComparison.Ordinal);
        Assert.Contains("Prefs.RefreshEffectiveAnimations();", desktop, StringComparison.Ordinal);
        Assert.Contains("EffectiveAnimations => Animations && Platform.SystemAnimationsEnabled()",
            File.ReadAllText(Source("Infrastructure/Preferences.cs")), StringComparison.Ordinal);
        Assert.Contains("if (resizeQueued) return;", desktop, StringComparison.Ordinal);
        var startPhone = File.ReadAllText(Source("Views/Phone/StartView.axaml"));
        Assert.DoesNotContain("<ScrollViewer", startPhone, StringComparison.Ordinal);
        Assert.Contains("Command=\"{Binding OpenHome}\"", startPhone, StringComparison.Ordinal);
        var axis = File.ReadAllText(Source("Infrastructure/SharedAxisTransition.cs"));
        Assert.Contains("if (from is not null) from.IsVisible = false;", axis, StringComparison.Ordinal);
        // Pas d'apparition en cascade ni d'ombre floue sur la carte d'accueil du téléphone.
        var reveal = File.ReadAllText(Source("Infrastructure/Reveal.cs"));
        Assert.Contains("if (Platform.IsMobile || PhoneLayout.Active) return;", reveal, StringComparison.Ordinal);
        var home = File.ReadAllText(Source("Views/Phone/HomeView.axaml"));
        Assert.DoesNotContain("BoxShadow", home, StringComparison.Ordinal);
        // L'accueil Fluent privilégie les pictogrammes légers et les commandes réelles.
        Assert.Contains("Classes=\"workrow\"", home, StringComparison.Ordinal);
        Assert.Contains("Kind=\"{Binding Icon}\"", home, StringComparison.Ordinal);
        Assert.Contains("ItemsSource=\"{Binding QuickActions}\"", home, StringComparison.Ordinal);
        Assert.DoesNotContain("Classes=\"rowillustration\"", home, StringComparison.Ordinal);
        Assert.DoesNotContain("featureavatar mini\"><Ellipse Classes=\"halo\" Fill=\"{Binding Brush}", home, StringComparison.Ordinal);
        // La vue d'un écran n'est cherchée par réflexion qu'une fois.
        Assert.Contains("ConcurrentDictionary", File.ReadAllText(Source("Views/ViewLocator.cs")), StringComparison.Ordinal);
    }

    [Fact]
    public void Demarrer_windows_separe_les_commandes_du_contenu_visuel()
    {
        var shell = File.ReadAllText(Source("ViewModels/Shell.cs"));
        Assert.Contains("public bool IsStartPage => current is StartPage;", shell, StringComparison.Ordinal);
        Assert.Contains("Raise(nameof(StartNavigation));", shell, StringComparison.Ordinal);
        Assert.Contains("IsStartPage && !Phone", shell, StringComparison.Ordinal);
        var frame = File.ReadAllText(Source("Views/MainView.axaml"));
        Assert.Contains("StartNavigation.OpenHome", frame, StringComparison.Ordinal);
        Assert.Contains("StartNavigation.NewActions", frame, StringComparison.Ordinal);
        Assert.Contains("LayoutTransformControl.anim Border#StartHero", frame, StringComparison.Ordinal);
        Assert.Contains("IsVisible=\"{Binding !IsStartPage}\"", frame, StringComparison.Ordinal);
        var start = File.ReadAllText(Source("Views/StartView.axaml"));
        Assert.DoesNotContain("Binding NewActions", start, StringComparison.Ordinal);
        Assert.DoesNotContain("Binding OpenHome", start, StringComparison.Ordinal);
        Assert.Contains("Binding Recommended", start, StringComparison.Ordinal);
        Assert.Contains("Binding RecentTools", start, StringComparison.Ordinal);
        Assert.Contains("AdaptiveTiles MinItemWidth=\"226\" MaxColumns=\"2\"", start, StringComparison.Ordinal);
        Assert.DoesNotContain("HorizontalScrollBarVisibility=\"Auto\"", start, StringComparison.Ordinal);
        Assert.Contains("Classes=\"startentry\"", frame, StringComparison.Ordinal);
        Assert.Contains("ShowWorkspaceTab", frame, StringComparison.Ordinal);
        var launch = File.ReadAllText(Source("ViewModels/Start.cs"));
        Assert.Contains("Shell.Recents", launch, StringComparison.Ordinal);
        Assert.Contains("i.PageType != typeof(CashierPage)", launch, StringComparison.Ordinal);
        Assert.Contains("recents.Clear();", shell, StringComparison.Ordinal);
        Assert.Contains("Binding Greeting", start, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"StartHero\"", start, StringComparison.Ordinal);
    }

    [Fact]
    public void La_typographie_est_homogene_et_pleine()
    {
        // Roboto en vraies graisses fixes : Medium et SemiBold ne retombent plus sur un trait fin sur Android.
        foreach (var weight in new[] { "Regular", "Medium", "SemiBold", "Bold" })
            Assert.True(File.Exists(Source($"Assets/Fonts/Roboto-{weight}.ttf")), weight);
        Assert.False(File.Exists(Source("Assets/Fonts/Roboto-Variable.ttf")));
        var nodes = Elements("Themes/Controls.axaml");
        // Graisse du texte courant : Medium sur le téléphone, Regular sur l'ordinateur comme dans Windows 11.
        Assert.Equal("{DynamicResource BodyWeight}", Setting(StyleOf(nodes, "TextBlock"), "FontWeight"));
        Assert.Equal("{DynamicResource BodyWeight}", Setting(StyleOf(nodes, ":is(TemplatedControl)"), "FontWeight"));
        var palette = File.ReadAllText(Source("Themes/Palette.axaml"));
        Assert.Contains("<FontWeight x:Key=\"BodyWeight\">Medium</FontWeight>", palette, StringComparison.Ordinal);
        var windows = File.ReadAllText(Source("Themes/Windows11.axaml"));
        Assert.Contains("<FontWeight x:Key=\"BodyWeight\">Normal</FontWeight>", windows, StringComparison.Ordinal);
        Assert.Equal("Normal", Setting(StyleOf(nodes, "TextBlock.muted"), "FontWeight"));
        Assert.Equal("Normal", Setting(StyleOf(nodes, "DataGridCell TextBlock"), "FontWeight"));
        var main = File.ReadAllText(Source("Views/MainView.axaml.cs"));
        Assert.Contains("TextRenderingMode.Antialias", main, StringComparison.Ordinal);
        Assert.Contains("TextHintingMode.Light", main, StringComparison.Ordinal);
    }
    [Fact]
    public void Le_demarrage_et_l_onglet_outils_restent_reserves_a_Windows()
    {
        var shell = File.ReadAllText(Source("ViewModels/Shell.cs"));
        Assert.Contains("Platform.IsMobile || Preferences.MobileLayout", shell, StringComparison.Ordinal);
        Assert.Contains("? new HomePage(this) : new StartPage(this)", shell, StringComparison.Ordinal);
        Assert.Contains("PhoneTabOrder.Where(t => !nativeMobile || t != typeof(StartPage))", shell, StringComparison.Ordinal);
        Assert.Contains("nativeMobile ? 3 : 4", shell, StringComparison.Ordinal);
        var sidebar = File.ReadAllText(Source("ViewModels/Sidebar.cs"));
        Assert.Contains("!Platform.IsMobile && !Preferences.MobileLayout && !shell.TeacherOnly", sidebar, StringComparison.Ordinal);
        Assert.Contains("Item(\"Démarrer\"", sidebar, StringComparison.Ordinal);
    }

    [Fact]
    public void Android16_commandes_tactiles_et_navigation_adaptative()
    {
        var styles = Elements("Themes/PhonePremium.axaml");
        var header = StyleOf(styles, "LayoutTransformControl.phone Button.phoneicon");
        Assert.Equal("48", Setting(header, "Width"));
        Assert.Equal("48", Setting(header, "Height"));
        var more = StyleOf(styles, "LayoutTransformControl.phone Button.phonemore");
        Assert.Equal("48", Setting(more, "MinWidth"));
        Assert.Equal("48", Setting(more, "MinHeight"));
        var indicator = StyleOf(styles, "LayoutTransformControl.phone Border.tabicon");
        Assert.Equal("16", Setting(indicator, "CornerRadius"));
        var compact = StyleOf(styles, "LayoutTransformControl.phone :is(UserControl).shortphone TextBlock#PhonePageHeading");
        Assert.Equal("2", Setting(compact, "MaxLines"));
        Assert.Equal("CharacterEllipsis", Setting(compact, "TextTrimming"));
        var frame = File.ReadAllText(Source("Views/PhoneFrame.axaml.cs"));
        Assert.Contains("e.NewSize.Height < 520 && e.NewSize.Width >= 420", frame, StringComparison.Ordinal);
        Assert.Contains("scrollInteractionRevision == interaction", frame, StringComparison.Ordinal);
        Assert.Contains("PointerWheelChangedEvent", frame, StringComparison.Ordinal);
        var view = Elements("Views/PhoneFrame.axaml");
        Assert.Equal("{Binding PhonePage.Heading}", Attr(Named(view, "PhonePageHeading"), "ToolTip.Tip"));
        foreach (var label in new[] { "Actions de la page", "Fermer le filtre", "Effacer la recherche" })
            Assert.Contains(view, node => Attr(node, "AutomationProperties.Name") == label);
    }

    [Fact]
    public void Le_style_Tecno_reste_mobile_et_conserve_les_commandes()
    {
        var palette = Elements("Themes/Palette.axaml");
        var bg = palette.Where(e => Attr(e, "Key") == "PhoneBgBrush").ToArray();
        Assert.Equal(2, bg.Length);
        Assert.Contains(bg, e => Attr(e, "Color") == "#101214");
        Assert.Contains(bg, e => Attr(e, "Color") == "#F5F7FA");
        var surface = palette.Where(e => Attr(e, "Key") == "PhoneSurfaceBrush").ToArray();
        Assert.Contains(surface, e => Attr(e, "Color") == "#22262B");
        Assert.Contains(surface, e => Attr(e, "Color") == "#FFFFFF");
        var columns = palette.Where(e => Attr(e, "Key") == "PhoneQuickColumns").ToArray();
        Assert.Equal(2, columns.Length);
        Assert.Contains(columns, e => e.Value == "2");
        Assert.Contains(columns, e => e.Value == "1");
        var home = Elements("Views/Phone/HomeView.axaml");
        Assert.Contains(home, e => Attr(e, "MaxColumns") == "{DynamicResource PhoneQuickColumns}");
        var styles = Elements("Themes/PhonePremium.axaml");
        var capsule = StyleOf(styles, "LayoutTransformControl.phone Button.phonesearchcapsule");
        Assert.Equal("26", Setting(capsule, "CornerRadius"));
        Assert.Equal("52", Setting(capsule, "MinHeight"));
        var groups = StyleOf(styles, "LayoutTransformControl.phone Border.phonegroup, LayoutTransformControl.phone Border.phoneblockcard, LayoutTransformControl.phone Border.workpanel, LayoutTransformControl.phone Border.mobilecard, LayoutTransformControl.phone Border.card, LayoutTransformControl.phone Border.tile");
        Assert.Equal("24", Setting(groups, "CornerRadius"));
        var iconSlot = StyleOf(styles, "LayoutTransformControl.phone Border.tecnoicon");
        Assert.Equal("40", Setting(iconSlot, "Width"));
        Assert.Equal("40", Setting(iconSlot, "Height"));
        var menuIcons = Elements("Views/PhoneFrame.axaml").Where(e => Attr(e, "Classes") == "tecnoicon")
            .SelectMany(e => e.Elements().Where(child => child.Name.LocalName == "Image")).ToList();
        var settingsIcons = Elements("Views/SettingsView.axaml").Where(e => Attr(e, "Classes") == "tecnoicon")
            .SelectMany(e => e.Elements().Where(child => child.Name.LocalName == "Image")).ToList();
        Assert.Equal(9, menuIcons.Count);
        Assert.Equal(2, settingsIcons.Count);
        Assert.All(menuIcons.Concat(settingsIcons), e =>
        {
            Assert.Equal("24", Attr(e, "Width"));
            Assert.Equal("24", Attr(e, "Height"));
            Assert.Equal("True", Attr(e, "UseLayoutRounding"));
        });
        Assert.Equal("0", Setting(groups, "BorderThickness"));
        var view = Elements("Views/PhoneFrame.axaml");
        Assert.Contains(view, e => Attr(e, "Classes") == "phonesearchcapsule settingssearchcontrol" &&
            Attr(e, "Command") == "{Binding SettingsSearch.Toggle}");
        Assert.Contains(view, e => Attr(e, "Click") == "OnAccountClick");
        Assert.Contains(view, e => Attr(e, "Click") == "OnLogoutClick");
        Assert.Contains(view, e => Attr(e, "ItemsSource") == "{Binding PhoneMenuBlocks}" &&
            Attr(e, "ItemTemplate") == "{StaticResource PhoneMenuCategoryCard}");
        Assert.Contains(view, e => Attr(e, "Classes") == "phonerow phonecategorycard" && Attr(e, "Command") == "{Binding Open}");
        Assert.Contains(view, e => Attr(e, "Text") == "{Binding Summary}" && Attr(e, "TextWrapping") == "Wrap");
        Assert.Contains(view, e => Attr(e, "Click") == "OnMenuCategoryBackClick");
        Assert.Contains(view, e => Attr(e, "Classes") == "tecnoicon");
    }

    [Fact]
    public void Les_acces_mobiles_utilisent_le_theme_Tecno_sans_carte_ni_changement_des_commandes()
    {
        var styles = Elements("Themes/PhonePremium.axaml");
        Assert.Equal("{DynamicResource PhoneBgBrush}",
            Setting(StyleOf(styles, "LayoutTransformControl.phone ScrollViewer.authpage"), "Background"));
        Assert.Equal("16", Setting(StyleOf(styles, "LayoutTransformControl.phone ScrollViewer.fluentaccess TextBox.authfield"), "CornerRadius"));
        var compact = Elements("Views/Phone/ConnectionCompactView.axaml");
        Assert.Equal("24", Setting(StyleOf(compact, "Button.connectmain"), "CornerRadius"));
        Assert.Equal("24", Setting(StyleOf(compact, "Button.connectsecondary"), "CornerRadius"));
        Assert.Equal("Transparent", Setting(StyleOf(compact, "Border.connectcard"), "Background"));
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Les_contrastes_des_champs_et_textes_mobiles_restent_accessibles(string theme)
    {
        var nodes = Elements("Themes/Palette.axaml");
        var dictionary = Assert.Single(nodes, e => e.Name.LocalName == "ResourceDictionary" && Attr(e, "Key") == theme);
        Avalonia.Media.Color Brush(string key) => Avalonia.Media.Color.Parse(
            Attr(Assert.Single(dictionary.Elements(), e => Attr(e, "Key") == key), "Color")!);
        void Check(string foreground, string background, double minimum)
        {
            var ratio = Scolia.Bureau.Infrastructure.ThemeContrast.Ratio(Brush(foreground), Brush(background));
            Assert.True(ratio >= minimum, $"{theme}: {foreground}/{background} = {ratio:F2}, minimum {minimum:F1}");
        }

        Check("PhoneOutlineBrush", "PhoneSurfaceBrush", 3);
        Check("PhoneOutlineBrush", "PhoneBgBrush", 3);
        Check("PhoneInkBrush", "PhoneBgBrush", 4.5);
        Check("PhoneSubtleBrush", "PhoneSurfaceBrush", 4.5);
        Check("PhoneSubtleBrush", "PhoneHeroBrush", 4.5);
        Check("PhoneQuickLeadInk", "PhoneQuickLeadSurface", 4.5);
        Check("OnAccentBrush", "AccentPressedBrush", 4.5);
        Check("AccentBrush", "AccentSoftBrush", 4.5);
        Check("MutedBrush", "NeutralSoftBrush", 4.5);
    }

    [Fact]
    public void Android16_configuration_et_actions_fixes_harmonisees()
    {
        var setup = Elements("Views/Phone/SetupView.axaml");
        Assert.Equal("{DynamicResource PhoneBgBrush}", Attr(Named(setup, "SetupRoot"), "Background"));
        foreach (var (selector, minimum) in new[] { ("Button.profileChoice", 68), ("Button.iossetupprimary", 52), ("Button.iossetupsecondary", 52) })
        {
            var style = StyleOf(setup, selector);
            Assert.Equal("12", Setting(style, "CornerRadius"));
            Assert.True(int.Parse(Setting(style, "MinHeight")!) >= minimum);
        }
        Assert.Equal("True", Attr(Named(setup, "SetupBodyScroll"), "ClipToBounds"));
        Assert.Equal("Disabled", Attr(Named(setup, "SetupBodyScroll"), "HorizontalScrollBarVisibility"));
        var styles = Elements("Themes/PhonePremium.axaml");
        Assert.Equal("16,16,0,0", Setting(StyleOf(styles, "LayoutTransformControl.phone Border.phonesheet"), "CornerRadius"));
        Assert.Equal("48", Setting(StyleOf(styles, "LayoutTransformControl.phone Button.stickyaction"), "MinHeight"));
        var view = Elements("Views/PhoneFrame.axaml");
        Assert.Equal("{DynamicResource PhoneCapsuleBrush}", Attr(Named(view, "CancelSheetButton"), "Background"));
        var network = Elements("Views/Phone/PosteView.axaml");
        Assert.DoesNotContain(network, e => e.Name.LocalName == "Button" && Attr(e, "Height") is "42" or "44" or "46");
    }

    [Fact]
    public void Le_suivi_mensuel_mobile_ne_tronque_pas_la_selection_des_exports()
    {
        var view = Elements("Views/MonthlyView.axaml");
        Assert.Contains(view, e => e.Name.LocalName == "DataGrid" && Attr(e, "IsVisible") == "{Binding NotPhone}" && Attr(e, "ItemsSource") == "{Binding Items}");
        Assert.Contains(view, e => e.Name.LocalName == "ItemsControl" && Attr(e, "ItemsSource") == "{Binding MobileRows}");
        Assert.Contains(view, e => Attr(e, "Command") == "{Binding $parent[ItemsControl].DataContext.MobileRowActions}");
        var vm = File.ReadAllText(Source("ViewModels/Monthly.cs"));
        Assert.Contains("MobilePageSize = 20", vm, StringComparison.Ordinal);
        Assert.Contains("Items.Skip((mobilePage - 1) * MobilePageSize).Take(MobilePageSize)", vm, StringComparison.Ordinal);
        Assert.Contains("MonthlyExportSelection.Fingerprint(Items.Select", vm, StringComparison.Ordinal);
        Assert.Contains("string.Equals(scope, loadedFilters, StringComparison.Ordinal)", vm, StringComparison.Ordinal);
        foreach (var name in new[] { "ExportExcel", "ExportPdf", "ExportWord" })
            Assert.Contains(view, e => Attr(e, "Command") == "{Binding " + name + "}");
    }

}
