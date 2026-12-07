using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using STS2RitsuLib;
using STS2RitsuLib.Data;
using STS2RitsuLib.Interop;
using STS2RitsuLib.Utils.Persistence;
using SeedReview.Config;
using SeedReview.Models;
using SeedReview.Review;

namespace SeedReview;

[ModInitializer(nameof(Initialize))]
public static class ModEntry
{
    public const string Id = "SeedReview";
    internal static Logger Logger { get; private set; } = null!;

    public static void Initialize()
    {
        var assembly = Assembly.GetExecutingAssembly();
        Logger = RitsuLibFramework.CreateLogger(Id);
        try
        {
            ModTypeDiscoveryHub.RegisterModAssembly(Id, assembly);

            using (RitsuLibFramework.BeginModDataRegistration(Id))
            {
                var store = RitsuLibFramework.GetDataStore(Id);
                store.Register<SeedReviewSettings>(
                    key: "settings",
                    fileName: "settings.json",
                    scope: SaveScope.Global,
                    defaultFactory: () => new SeedReviewSettings(),
                    autoCreateIfMissing: true);

                var runStore = RitsuLibFramework.GetRunSavedDataStore(Id);
                ReviewRuntime.Slot = runStore.Register<ReviewRunState>(
                    key: "review",
                    defaultFactory: () => new ReviewRunState());
            }

            SettingsPage.Register(Id);

            var harmony = new Harmony(Id);
            try
            {
                harmony.PatchAll();
            }
            catch
            {
                harmony.UnpatchAll(Id);
                throw;
            }

            Logger.Info($"SeedReview initialized ({assembly.GetName().Version}).");
        }
        catch (Exception error)
        {
            Logger.Error($"SeedReview initialization failed: {error}");
            throw;
        }
    }
}
