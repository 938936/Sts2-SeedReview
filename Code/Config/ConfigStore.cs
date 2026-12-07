using MegaCrit.Sts2.Core.Logging;
using STS2RitsuLib;

namespace SeedReview.Config;

internal static class ConfigStore
{
    internal static SeedReviewSettings Current
    {
        get
        {
            try
            {
                return RitsuLibFramework.GetDataStore(ModEntry.Id).Get<SeedReviewSettings>("settings");
            }
            catch (Exception error)
            {
                Log.Warn($"SeedReview: settings unavailable, using defaults: {error.Message}");
                return new SeedReviewSettings();
            }
        }
    }
}
