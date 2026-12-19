namespace BarretApi.Core.Configuration;

/// <summary>
/// Configuration for the NASA GIBS Worldview Snapshot API client.
/// </summary>
public sealed class NasaGibsOptions
{
	public const string SectionName = "NasaGibs";
	public const string Noaa21 = "VIIRS_NOAA21_CorrectedReflectance_TrueColor";
	private const string Terra = "MODIS_Terra_CorrectedReflectance_TrueColor";
	private const string SuomiNpp = "VIIRS_SNPP_CorrectedReflectance_TrueColor";

	public string BaseUrl { get; set; } = "https://wvs.earthdata.nasa.gov/api/v1/snapshot";

	public string DefaultLayer { get; set; } = Noaa21;

	public string[] SupportedLayers { get; set; } =
	[
		Terra,
		"MODIS_Aqua_CorrectedReflectance_TrueColor",
		SuomiNpp,
		"VIIRS_NOAA20_CorrectedReflectance_TrueColor",
		Noaa21
	];

	public double BboxSouth { get; set; } = 38.40;

	public double BboxWest { get; set; } = -84.82;

	public double BboxNorth { get; set; } = 42.32;

	public double BboxEast { get; set; } = -80.52;

	public int ImageWidth { get; set; } = 1024;

	public int ImageHeight { get; set; } = 768;

	/// <summary>
	/// Earliest available imagery date per layer. Used for date validation.
	/// </summary>
	public static readonly Dictionary<string, DateOnly> LayerStartDates = new()
	{
		[Terra] = new DateOnly(2000, 2, 24),
		["MODIS_Aqua_CorrectedReflectance_TrueColor"] = new DateOnly(2002, 7, 4),
		[SuomiNpp] = new DateOnly(2015, 11, 24),
		["VIIRS_NOAA20_CorrectedReflectance_TrueColor"] = new DateOnly(2018, 1, 5),
		[Noaa21] = new DateOnly(2023, 2, 10)
	};

	// Worldview can return an all-black JPEG with HTTP 200 after a mission ends.
	public static readonly IReadOnlyDictionary<string, DateOnly> LayerEndDates = new Dictionary<string, DateOnly>
	{
		[Terra] = new DateOnly(2026, 12, 1),
		[SuomiNpp] = new DateOnly(2026, 11, 2)
	};

	public string ResolveLayer(string? layer, DateOnly date)
	{
		if (!string.IsNullOrWhiteSpace(layer) &&
			(!LayerEndDates.TryGetValue(layer, out var lastDate) || date <= lastDate))
		{
			return layer;
		}

		if (LayerEndDates.TryGetValue(DefaultLayer, out var defaultEnd) && date > defaultEnd)
		{
			return Noaa21;
		}

		// Preserve date-only requests from before NOAA-21's archive began.
		return DefaultLayer == Noaa21 && date < LayerStartDates[Noaa21] ? Terra : DefaultLayer;
	}
}
