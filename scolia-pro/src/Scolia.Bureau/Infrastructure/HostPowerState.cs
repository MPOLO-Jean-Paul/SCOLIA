namespace Scolia.Bureau.Infrastructure;

/// <summary>Les restrictions sont indépendantes : l'exemption Doze n'autorise pas
/// automatiquement l'activité restreinte, l'économie de données ni Low Power Standby.
/// Un état inconnu n'est pas une preuve de disponibilité.</summary>
public sealed record HostPowerState(bool? BatteryExempt, bool? AppRestricted, bool? LowPowerStandbyRestricted,
    bool? BatterySaver, bool? MeteredBackgroundRestricted, string Network)
{
    public bool Ready => BatteryExempt == true && AppRestricted == false &&
        LowPowerStandbyRestricted == false && MeteredBackgroundRestricted == false;

    /// <summary>En veille restreinte, un échec HTTP peut venir du système, pas de Kestrel.
    /// N'interrompre ni la base ni les clients pour réparer ce que seul Android autorise.</summary>
    public bool DeferRecovery(bool visible, bool deviceIdle, bool interactive) => !visible &&
        (AppRestricted != false || (!interactive && LowPowerStandbyRestricted != false) ||
        (deviceIdle && BatteryExempt != true));

    private static string State(bool? value, string yes, string no) => value switch
    { true => yes, false => no, _ => "non vérifié" };

    public string Description =>
        $"Exemption batterie : {State(BatteryExempt, "accordée", "non accordée")}\n" +
        $"Restriction d'activité : {State(AppRestricted, "active", "non détectée")}\n" +
        $"Veille renforcée : {State(LowPowerStandbyRestricted, "peut couper le réseau", "non détectée")}\n" +
        $"Économie d'énergie : {State(BatterySaver, "activée", "désactivée")}\n" +
        $"Données en arrière-plan (réseau mesuré) : {State(MeteredBackgroundRestricted, "restreintes", "non restreintes")}\n" +
        $"Réseau par défaut : {Network} (le partage local peut être distinct).";
}
