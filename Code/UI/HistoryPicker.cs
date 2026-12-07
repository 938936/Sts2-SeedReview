using Godot;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;

namespace SeedReview.UI;

internal static class HistoryPicker
{
    internal static void Show(Action<RunHistory, string> onPicked)
    {
        var (window, content) = WindowKit.CreateListWindow("选择历史对局进行复盘");
        WindowKit.AddLabel(content,
            "从存档 1 / 2 / 3 的历史记录中挑选一局。列表按时间从新到旧排列。", 14);

        var tabs = new HBoxContainer();
        tabs.AddThemeConstantOverride("separation", 8);
        content.AddChild(tabs);

        var scroll = WindowKit.AddScroll(content);
        var list = WindowKit.AddColumn(scroll);

        var currentProfile = 1;
        try
        {
            currentProfile = SaveManager.Instance.CurrentProfileId;
        }
        catch
        {
            // Ignore: profile may not be initialized yet.
        }

        var refresh = new Action<int>(profile =>
        {
            foreach (var child in list.GetChildren())
                child.QueueFree();
            var entries = Load(profile);
            if (entries.Count == 0)
            {
                WindowKit.AddLabel(list, "该存档没有历史记录。", 15);
                return;
            }

            foreach (var entry in entries)
            {
                var text = Describe(entry.History);
                var row = new HBoxContainer();
                row.AddThemeConstantOverride("separation", 8);
                list.AddChild(row);

                var button = new Button
                {
                    Text = text,
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    CustomMinimumSize = new Vector2(0, 42),
                    Alignment = HorizontalAlignment.Left
                };
                button.Pressed += () =>
                {
                    window.QueueFree();
                    onPicked(entry.History, entry.RawJson);
                };
                row.AddChild(button);
            }
        });

        for (var profile = 1; profile <= 3; profile++)
        {
            var id = profile;
            var tab = WindowKit.AddButton(tabs, id == currentProfile ? $"存档 {id}（当前）" : $"存档 {id}", () => refresh(id), 34);
            tab.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        }

        WindowKit.AddButton(content, "取消", window.QueueFree, 36);
        refresh(currentProfile);
    }

    private static List<(RunHistory History, string RawJson)> Load(int profile)
    {
        var result = new List<(RunHistory, string)>();
        var accountRoot = UserDataPathProvider.GetAccountScopedBasePath(null);
        var candidates = new[]
        {
            UserDataPathProvider.GetProfileScopedBasePath(profile) + "/saves/history",
            $"{accountRoot}/profile{profile}/saves/history"
        }.Distinct();

        foreach (var relative in candidates)
        {
            var path = ProjectSettings.GlobalizePath(relative);
            if (!Directory.Exists(path))
                continue;
            foreach (var file in Directory.GetFiles(path, "*.run"))
            {
                try
                {
                    var json = File.ReadAllText(file);
                    var read = JsonSerializationUtility.FromJson<RunHistory>(json);
                    if (read.Success && read.SaveData != null)
                        result.Add((read.SaveData, json));
                }
                catch (Exception error)
                {
                    Log.Warn($"SeedReview: could not read history {Path.GetFileName(file)}: {error.Message}");
                }
            }
        }

        return result
            .GroupBy(r => r.Item1.StartTime)
            .Select(g => g.First())
            .OrderByDescending(r => r.Item1.StartTime)
            .ToList();
    }

    private static string Describe(RunHistory history)
    {
        var player = history.Players.FirstOrDefault();
        var character = "未知角色";
        if (player != null)
        {
            var model = ModelDb.GetByIdOrNull<CharacterModel>(player.Character);
            character = model?.Title.GetFormattedText() ?? player.Character.Entry;
        }

        var time = DateTimeOffset.FromUnixTimeSeconds(history.StartTime).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        var result = history.Win ? "胜利" : history.WasAbandoned ? "放弃" : "失败";
        var floors = history.MapPointHistory.Sum(a => a.Count);
        var mode = history.GameMode.ToString();
        return $"{time}  |  {character}  |  A{history.Ascension}  |  {mode}  |  种子 {history.Seed}  |  {result}  |  {floors} 层";
    }
}
