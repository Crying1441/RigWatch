namespace RigWatch.Core.Settings;

public sealed record StatePrice(string Code, string Name, double PerKwh);

/// <summary>
/// Average US home electricity prices, built in so that nobody's location has to leave their PC. From the U.S. Energy
/// Information Administration, Electric Power Monthly, table 5.6.B (residential, year to date):
/// https://www.eia.gov/electricity/monthly/epm_table_grapher.php?t=epmt_5_6_b
/// To update, replace the numbers (cents per kWh) and <see cref="Period"/>.
/// </summary>
public static class ElectricityPrices
{
    public const string Period = "January to October 2026";

    /// <summary>The choice for people who don't pick a state.</summary>
    public const string Average = "US";

    public static readonly IReadOnlyList<StatePrice> All = new (string Code, string Name, double Cents)[]
    {
        (Average, "US average", 18.22),
        ("AL", "Alabama", 16.55), ("AK", "Alaska", 27.48), ("AZ", "Arizona", 15.32), ("AR", "Arkansas", 13.85),
        ("CA", "California", 32.40), ("CO", "Colorado", 16.93), ("CT", "Connecticut", 27.27), ("DE", "Delaware", 18.21),
        ("DC", "District of Columbia", 25.09), ("FL", "Florida", 15.26), ("GA", "Georgia", 15.54), ("HI", "Hawaii", 46.97),
        ("ID", "Idaho", 13.15), ("IL", "Illinois", 19.28), ("IN", "Indiana", 17.13), ("IA", "Iowa", 14.58),
        ("KS", "Kansas", 15.34), ("KY", "Kentucky", 14.12), ("LA", "Louisiana", 13.30), ("ME", "Maine", 30.34),
        ("MD", "Maryland", 21.40), ("MA", "Massachusetts", 30.33), ("MI", "Michigan", 21.95), ("MN", "Minnesota", 16.48),
        ("MS", "Mississippi", 15.01), ("MO", "Missouri", 14.41), ("MT", "Montana", 14.35), ("NE", "Nebraska", 13.08),
        ("NV", "Nevada", 13.38), ("NH", "New Hampshire", 27.28), ("NJ", "New Jersey", 24.09), ("NM", "New Mexico", 15.59),
        ("NY", "New York", 29.12), ("NC", "North Carolina", 15.14), ("ND", "North Dakota", 12.68), ("OH", "Ohio", 18.91),
        ("OK", "Oklahoma", 14.06), ("OR", "Oregon", 15.56), ("PA", "Pennsylvania", 21.31), ("RI", "Rhode Island", 29.54),
        ("SC", "South Carolina", 16.05), ("SD", "South Dakota", 14.83), ("TN", "Tennessee", 13.68), ("TX", "Texas", 16.03),
        ("UT", "Utah", 13.18), ("VT", "Vermont", 24.17), ("VA", "Virginia", 17.09), ("WA", "Washington", 14.52),
        ("WV", "West Virginia", 15.72), ("WI", "Wisconsin", 19.08), ("WY", "Wyoming", 14.22),
    }.Select(p => new StatePrice(p.Code, p.Name, Math.Round(p.Cents / 100, 4))).ToList();

    public static StatePrice? Find(string? code) => All.FirstOrDefault(p => p.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
}
