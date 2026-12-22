using DirectPartySync.Contracts.Ui;
using DirectPartySync.Plugins;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Combat;
using static DirectPartySync.Plugins.Paint;

namespace DirectPartySync.SkinChanger;

// SkinChanger's part of the appearance screen: the character skin, the card art packs of each category, single
// cards and enemy looks. Changes show at once; 戻る puts back what was there when the screen opened.
internal sealed class SkinPage : IAppearancePage
{
    private static string HostsChoice => Tr.T("skin.hostsChoice");
    private const string CardPool = "cards:", Enemies = "enemies:";

    // While the screen is open, what is chosen may only be there to be looked at.
    internal static bool IsOpen { get; private set; }

    // What one category looked like before it was first changed.
    private sealed record Before(SkinBridge.Row[] Rows, Dictionary<CardModel, string> Picks);

    private sealed class NoteLine(IAppearanceHost host)
    {
        internal string Text { get => host.Note; set => host.Note = value; }
    }

    // Godot has a control of the same name.
    private static Color Panel => Paint.Panel;

    private readonly IAppearanceHost host;
    private readonly NoteLine note;

    internal SkinPage(IAppearanceHost host)
    {
        this.host = host;
        note = new NoteLine(host);
        IsOpen = true;
    }

    private VBoxContainer content => host.Content;
    private VBoxContainer preview => host.Preview;
    private Control root => host.Root;
    private CharacterModel? character => host.Character;
    private string groupName => host.TargetName;
    // The card category that is chosen: a character's, or one of the common ones.
    private string group => character?.CardPool.Title ??
        (host.TargetId is { } id && id.StartsWith(CardPool, StringComparison.Ordinal) ? id[CardPool.Length..] : "");
    private string? enemyCategory => host.TargetId is { } id && id.StartsWith(Enemies, StringComparison.Ordinal)
        ? id[Enemies.Length..] : null;
    private void Run(Action action) => host.Run(action);
    private void Draw() => host.Redraw();

    private readonly Dictionary<string, Before> packsBefore = [];
    private readonly Dictionary<string, string> skinsBefore = [];
    private readonly Dictionary<string, (SkinBridge.Row[] Rows, Dictionary<string, string> Picks)> enemiesBefore = [];
    private string? enemy, viewed, focused;
        private readonly Dictionary<string, Control> stages = [];
        private readonly Dictionary<string, ImageTexture> pictures = [];
        private readonly Dictionary<string, List<TextureRect>> waiting = [];
        private readonly Queue<(string Key, Vector2 Size, Func<NCreatureVisuals> Make, string Group, string Option,
            string Restore)> jobs = new();
        private bool taking;
        // A look that is only chosen while it is being looked at, so that it can move.
        private (string Group, string Original, string Shown)? trial;
        private readonly Dictionary<string, CardModel[]> cardsOf = [];

    public bool HasPreview => true;

    public IReadOnlyList<AppearanceTab> Tabs =>
    [
        new("skin", Tr.T("skin.tab.skin"), () => Run(DrawSkins), Selected: () => viewed = null),
        new("cards", Tr.T("skin.tab.cards"), () => Run(DrawPacks), Preferred: true),
    ];

    public IReadOnlyList<AppearanceTargets> Targets
    {
        get
        {
            var own = ModelDb.AllCharacters.Select(item => item.CardPool.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var pools = SkinBridge.CardGroups().Where(entry => !own.Contains(entry.Id) && Cards(entry.Id).Length > 0)
                .Select(entry => new AppearanceTarget(CardPool + entry.Id, entry.Id.ToLowerInvariant() switch
                {
                    "colorless" => Tr.T("skin.group.colorless"), "ancients" => Tr.T("skin.group.ancients"), "misc" => Tr.T("skin.group.misc"), _ => entry.Name
                }, () => Run(DrawPacks), "cards")).ToArray();
            var enemies = SkinBridge.EnemyCategories().Where(category => SkinBridge.EnemyRows(category.Id).Length > 0)
                .Select(category => new AppearanceTarget(Enemies + category.Id, category.Id == "events" ? Tr.T("skin.group.events") :
                    ModelDb.Acts.FirstOrDefault(act => category.Id.Equals("act:" + act.Id.Entry, StringComparison.OrdinalIgnoreCase))
                        ?.Title.GetFormattedText() ?? category.Id, () => Run(DrawEnemies))).ToArray();
            return [new(Tr.T("skin.targets.cards"), pools), new(Tr.T("skin.targets.enemies"), enemies)];
        }
    }

    public AppearanceReset? Reset
    {
        get
        {
            string scope = Scope;
            return new(Tr.T("skin.reset.title", groupName), Tr.T("skin.reset.body", scope), ConfirmStandard);
        }
    }

    // The last "what will be reset" text put in the note, to tell it from a message that must stay.
    private string rangeNote = "";

    private string Scope => enemyCategory != null ? Tr.T("skin.scope.enemies") :
        character != null ? Tr.T("skin.scope.character") : Tr.T("skin.scope.cards");

    public void Redrawing() => EndTrial();

    public void Heading()
    {
        if (SkinShare.Following && note.Text.Length == 0) note.Text = HostsChoice;
        if (note.Text.Length == 0 || note.Text == rangeNote)
            note.Text = rangeNote = character != null ? Tr.T("skin.range.voice", Scope) : Tr.T("skin.range", Scope);
        // Closing selects the character again, which puts this back to the one the game shows.
        if (enemyCategory != null || character != null)
            SkinBridge.Show(enemyCategory is { } shown
                ? SkinBridge.EnemyCategories().First(entry => entry.Id == shown).Enemies
                : [group]);
        if (enemyCategory == null)
            content.AddChild(Text(Tr.T("skin.sharedLook"), 20, Dim));
    }

    public void TargetChanged() => (enemy, viewed, focused) = (null, null, null);

    public void Closed()
    {
        EndTrial();
        IsOpen = false;
    }

    private static string Mod(string option) => option.Split("::")[0];
    private static string Short(string name) => name.Split(" · ")[0];

    // The one answer to "whose art does this card show now", for counts and labels alike.
    private static (string Mod, string Name) Applied(CardModel card)
    {
        string current = SkinBridge.Current(card);
        if (current == SkinBridge.Base) return (SkinBridge.Base, Tr.T("skin.standard"));
        var option = SkinBridge.Options(card).FirstOrDefault(found => found.Id == current);
        return (Mod(current), Short(option?.Name ?? Mod(current)));
    }

    // A box that can be chosen. Gold edge: in use. Blue edge: being looked at.
    private static PanelContainer Choice(bool applied, bool viewed, Control body, Action pressed, string id,
        string tooltip)
    {
        var box = new PanelContainer();
        var style = Card(applied || viewed ? Lit : Panel, 8);
        style.BorderColor = viewed ? Viewed : applied ? Gold : new Color(Dim, 0.35f);
        style.SetBorderWidthAll(applied || viewed ? 3 : 1);
        box.AddThemeStyleboxOverride("panel", style);
        box.AddChild(body);
        var button = new Button { Flat = true, FocusMode = Control.FocusModeEnum.None };
        button.SetMeta("dps_choice", id);
        button.TooltipText = tooltip;
        button.Pressed += pressed;
        box.AddChild(button);
        return box;
    }
    private static Label Centered(string text, int size, Color color, float width)
    {
        var label = Text(text, size, color);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.CustomMinimumSize = new Vector2(width, 0);
        label.ClipText = true;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        label.TooltipText = text;
        label.MouseFilter = Control.MouseFilterEnum.Pass;
        return label;
    }
        private CardModel[] Cards(string id)
        {
            if (!cardsOf.TryGetValue(id, out var cards))
                cardsOf[id] = cards = ModelDb.AllCards
                    .Where(card => SkinBridge.Belongs(card, id))
                    .OrderBy(card => card.Rarity).ThenBy(card => card.Title, StringComparer.CurrentCulture).ToArray();
            return cards;
        }
        // The one look of every preview: a heading, a framed stage, the name and whether it is in use.
        private void Preview(Control body, string name, (string Text, Color Color) state)
        {
            preview.AddChild(Text(Tr.T("skin.preview"), 24, Gold));
            var frame = new PanelContainer();
            frame.AddThemeStyleboxOverride("panel", Card(Panel, 10));
            frame.AddChild(body);
            preview.AddChild(frame);
            var title = Centered(Short(name), 26, Colors.White, 500);
            title.TooltipText = name;
            preview.AddChild(title);
            preview.AddChild(Centered(state.Text, 20, state.Color, 500));
        }
        private void Try(string id, string original, string shown)
        {
            Forget(id);
            SkinBridge.SetCharacterSkin(id, shown);
            trial = (id, original, shown);
        }

        // Puts the real choice back. Everything that reads or saves choices runs after this.
        private void EndTrial()
        {
            if (trial is not { } was) return;
            trial = null;
            Run(() => SkinBridge.SetCharacterSkin(was.Group, was.Original));
            Forget(was.Group);
        }

        // A live picture made under another choice must not be shown again.
        private void Forget(string id)
        {
            foreach (string key in stages.Keys.Where(key => key.StartsWith(id + "|", StringComparison.Ordinal)).ToArray())
                stages.Remove(key);
        }

        // What is in use is drawn live in its own small viewport. Anything else can only be drawn while it is
        // chosen, so it is chosen for a few frames, photographed, and put back.
        private void Stage(Control host, string key, Vector2 size, Func<NCreatureVisuals> make,
            (string Group, string Option, string Restore)? other = null)
        {
            key = $"{key}|{size}";
            if (other is { } choice && choice.Option != choice.Restore)
            {
                var still = new TextureRect
                {
                    CustomMinimumSize = size, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Ignore
                };
                host.AddChild(still);
                if (pictures.TryGetValue(key, out var picture)) { still.Texture = picture; return; }
                if (!waiting.TryGetValue(key, out var frames))
                {
                    waiting[key] = frames = [];
                    jobs.Enqueue((key, size, make, choice.Group, choice.Option, choice.Restore));
                    Callable.From(Photograph).CallDeferred();
                }
                frames.Add(still);
                return;
            }
            if (stages.TryGetValue(key, out var kept) && GodotObject.IsInstanceValid(kept))
            {
                kept.GetParent()?.RemoveChild(kept);
                host.AddChild(kept);
                return;
            }
            var container = new SubViewportContainer
            {
                CustomMinimumSize = size, Stretch = true, MouseFilter = Control.MouseFilterEnum.Ignore
            };
            var viewport = new SubViewport { TransparentBg = true, Size = (Vector2I)size };
            container.AddChild(viewport);
            host.AddChild(container);
            try
            {
                Place(viewport, make(), size);
                stages[key] = container;
            }
            catch (Exception error)
            {
                GD.PushWarning($"[DPS SkinChanger] thumbnail {key}: {error}");
                host.AddChild(Text(Tr.T("skin.cannotShow"), 18, Dim));
            }
        }

        // Feet near the bottom, scaled to fit.
        private static void Place(SubViewport viewport, NCreatureVisuals visuals, Vector2 size)
        {
            viewport.AddChild(visuals);
            var bounds = visuals.Bounds;
            float scale = Math.Min(1.3f, Math.Min(size.X / Math.Max(1, bounds.Size.X), size.Y / Math.Max(1, bounds.Size.Y)) * 0.85f);
            visuals.Scale = Vector2.One * scale;
            visuals.Position = new Vector2(size.X / 2, size.Y * 0.94f) -
                new Vector2(bounds.Position.X + bounds.Size.X / 2, bounds.Position.Y + bounds.Size.Y) * scale;
            visuals.SpineBody?.GetAnimationState().SetAnimation("idle_loop", true);
        }

        // One at a time, with clicks held back: nothing else may see the choice that is only there for the picture.
        private async void Photograph()
        {
            if (taking || jobs.Count == 0 || !GodotObject.IsInstanceValid(root)) return;
            taking = true;
            var tree = root.GetTree();
            var blocker = new Control { MouseFilter = Control.MouseFilterEnum.Stop, ZIndex = 50 };
            blocker.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            root.AddChild(blocker);
            while (jobs.Count > 0 && GodotObject.IsInstanceValid(root))
            {
                var job = jobs.Dequeue();
                SubViewport? viewport = null;
                try
                {
                    SkinBridge.SetCharacterSkin(job.Group, job.Option);
                    viewport = new SubViewport
                    {
                        TransparentBg = true, Size = (Vector2I)job.Size,
                        RenderTargetUpdateMode = SubViewport.UpdateMode.Always
                    };
                    root.AddChild(viewport);
                    Place(viewport, job.Make(), job.Size);
                    for (int frame = 0; frame < 8; frame++)
                        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    if (!GodotObject.IsInstanceValid(viewport)) break;
                    var picture = ImageTexture.CreateFromImage(viewport.GetTexture().GetImage());
                    pictures[job.Key] = picture;
                    foreach (var still in waiting[job.Key].Where(GodotObject.IsInstanceValid)) still.Texture = picture;
                }
                catch (Exception error) { GD.PushWarning($"[DPS SkinChanger] thumbnail {job.Key}: {error}"); }
                finally
                {
                    Run(() => SkinBridge.SetCharacterSkin(job.Group,
                        trial is { } now && now.Group == job.Group ? now.Shown : job.Restore));
                    waiting.Remove(job.Key);
                    if (viewport != null && GodotObject.IsInstanceValid(viewport)) viewport.QueueFree();
                }
            }
            if (GodotObject.IsInstanceValid(blocker)) blocker.QueueFree();
            taking = false;
        }

        // As a fight makes them: some skin MODs change a character there and nowhere else, so the model
        // alone would show the game's own look. A throwaway player stands in for the one who will play.
        private static NCreatureVisuals Visuals(CharacterModel model)
        {
            try
            {
                return MegaCrit.Sts2.Core.Entities.Players.Player
                    .CreateForNewRun(model, MegaCrit.Sts2.Core.Unlocks.UnlockState.all, 1).Creature.CreateVisuals()!;
            }
            catch (Exception error)
            {
                GD.PushWarning($"[DPS SkinChanger] preview of {model.Id.Entry} from the model: {error.GetBaseException().Message}");
                return model.CreateVisuals();
            }
        }
        private void DrawSkins()
        {
            var model = character!;
            string current = SkinBridge.CharacterSkin(group);
            var options = SkinBridge.CharacterSkins(group);
            string shown = options.Any(option => option.Id == viewed) ? viewed! : current;
            content.AddChild(Text(Tr.T("skin.available", options.Length), 22, Colors.White));
            var grid = new HFlowContainer();
            grid.AddThemeConstantOverride("h_separation", 12);
            grid.AddThemeConstantOverride("v_separation", 12);
            content.AddChild(grid);
            if (shown != current) Try(group, current, shown);
            foreach (var (id, name) in options)
            {
                var body = new VBoxContainer();
                grid.AddChild(Choice(id == current, id == shown && id != current, body,
                    () => Run(() => { viewed = id; Draw(); }), $"skin:{id}", name));
                var state = id == current ? State(true) : id == shown ? (Tr.T("skin.viewing"), Viewed) : State(false);
                Stage(body, $"{group}|{id}", new Vector2(240, 290),
                    () => Visuals(model), (group, id, shown));
                body.AddChild(Centered(Short(name), 22, Colors.White, 240));
                body.AddChild(Centered(state.Item1, 18, state.Item2, 240));
            }

            var box = new VBoxContainer();
            Preview(box, options.FirstOrDefault(option => option.Id == shown).Name ?? Tr.T("skin.standard"),
                shown == current ? State(true) : (Tr.T("skin.viewing"), Viewed));
            Stage(box, $"{group}|{shown}|large", new Vector2(500, 480), () => Visuals(model));
            if (shown != current)
                preview.AddChild(Flat(Tr.T("skin.applySkin"), true, () => Run(() =>
                {
                    EndTrial();
                    skinsBefore.TryAdd(group, current);
                    SkinBridge.SetCharacterSkin(group, shown);
                    note.Text = "";
                    Draw();
                })));
        }
        // Priority rows, one entry per MOD, highest first.
        private static List<(string Mod, SkinBridge.Row[] Rows)> Packs(SkinBridge.Row[] rows) => rows
            .GroupBy(row => Mod(row.Id)).Select(entry => (entry.Key, entry.ToArray())).ToList();

        private void ChangeEnemies(Action change)
        {
            if (HostDecides()) { Draw(); return; }
            Run(() =>
            {
                EndTrial();
                RememberEnemies(enemyCategory!);
                change();
                note.Text = "";
                Draw();
            });
        }

        private void RememberEnemies(string category)
        {
            if (enemiesBefore.ContainsKey(category)) return;
            enemiesBefore[category] = (SkinBridge.EnemyRows(category), SkinBridge.EnemyCategories()
                .First(entry => entry.Id == category).Enemies.ToDictionary(id => id, SkinBridge.EnemyPick));
        }

        private static string FullLook(string enemy)
        {
            string current = SkinBridge.CharacterSkin(enemy);
            return SkinBridge.EnemySkins(enemy).FirstOrDefault(option => option.Id == current).Name ?? Tr.T("skin.standard");
        }

        private static string EnemyName(string id) => Monster(id)?.Title.GetFormattedText() ?? SkinBridge.GroupName(id);

        private static MonsterModel? Monster(string id) => ModelDb.Monsters.FirstOrDefault(monster =>
            monster.Id.Entry.Equals(id, StringComparison.OrdinalIgnoreCase));

        private void DrawEnemies()
        {
            string category = enemyCategory!;
            var enemies = SkinBridge.EnemyCategories().First(entry => entry.Id == category).Enemies
                .Where(id => SkinBridge.EnemySkins(id).Length > 1).ToArray();
            var rows = SkinBridge.EnemyRows(category);
            var packs = Packs(rows);
            content.AddChild(Text(Tr.T("skin.enemy.order"), 20, Dim));
            for (int i = 0; i < packs.Count; i++)
            {
                var (mod, variants) = packs[i];
                bool on = variants.Any(row => row.Enabled);
                content.AddChild(PackRow(packs, i, (Tr.T("skin.enemy.pack", variants.Max(row => row.Coverage), on ? Tr.T("skin.enabled") : Tr.T("common.notApplied")),
                    on ? Used : Dim),
                    value => ChangeEnemies(() =>
                    {
                        foreach (var row in variants) SkinBridge.EnableEnemy(category, row.Id, value);
                    }),
                    ids => ChangeEnemies(() => SkinBridge.OrderEnemy(category, ids)), null));
            }

            content.AddChild(new HSeparator());
            content.AddChild(Text(Tr.T("skin.enemy.list"), 22, Colors.White));
            var list = new HFlowContainer();
            list.AddThemeConstantOverride("h_separation", 12);
            list.AddThemeConstantOverride("v_separation", 12);
            content.AddChild(list);
            if (enemy == null || !enemies.Contains(enemy)) { enemy = enemies.FirstOrDefault(); viewed = null; }
            foreach (string id in enemies)
            {
                if (Monster(id) is not { } monster) continue;
                var body = new VBoxContainer();
                list.AddChild(Choice(false, id == enemy, body,
                    () => Run(() => { enemy = id; viewed = null; Draw(); }), $"enemy:{id}",
                    $"{EnemyName(id)}\n{FullLook(id)}"));
                string held = SkinBridge.EnemyPick(id);
                Stage(body, $"{id}|now:{SkinBridge.CharacterSkin(id)}", new Vector2(190, 170), monster.CreateVisuals,
                    id == enemy && viewed != null && viewed != held ? (id, held, viewed) : null);
                body.AddChild(Centered(EnemyName(id), 20, Colors.White, 190));
                bool own = SkinBridge.EnemyPick(id) != SkinBridge.Follow;
                body.AddChild(Centered((own ? "★ " : "") + Short(FullLook(id)), 17,
                    SkinBridge.CharacterSkin(id) == SkinBridge.Base ? Dim : Used, 190));
            }
            if (enemy == null || Monster(enemy) is not { } shownModel) return;

            string target = enemy, pick = SkinBridge.EnemyPick(target);
            var options = SkinBridge.EnemySkins(target).Prepend((SkinBridge.Follow, Tr.T("skin.enemy.auto"))).ToArray();
            string shown = options.Any(option => option.Item1 == viewed) ? viewed! : pick;
            // "Automatic" depends on the order above, so its picture is made again when that changes.
            string order = string.Join(",", rows.Select(row => row.Id + row.Enabled));
            if (shown != pick) Try(target, pick, shown);
            var stage = new VBoxContainer();
            Preview(stage, Tr.T("skin.enemy.title", EnemyName(target), options.First(option => option.Item1 == shown).Item2),
                shown == pick ? State(true) : (Tr.T("skin.viewing"), Viewed));
            Stage(stage, $"{target}|{shown}|{order}|large", new Vector2(500, 330), shownModel.CreateVisuals);
            if (shown != pick)
                preview.AddChild(Flat(Tr.T("skin.applyLook"), true,
                    () => ChangeEnemies(() => SkinBridge.SetCharacterSkin(target, shown))));
            var choices = new HFlowContainer();
            choices.AddThemeConstantOverride("h_separation", 10);
            preview.AddChild(choices);
            foreach (var (id, name) in options)
            {
                var body = new VBoxContainer();
                choices.AddChild(Choice(id == pick, id == shown && id != pick, body,
                    () => Run(() => { viewed = id; Draw(); }), $"look:{id}", name));
                Stage(body, $"{target}|{id}|{order}", new Vector2(150, 140), shownModel.CreateVisuals, (target, id, shown));
                body.AddChild(Centered(id == SkinBridge.Follow ? Tr.T("skin.auto") : Short(name), 17, Colors.White, 150));
                body.AddChild(Centered(id == pick ? Tr.T("common.applied") : Tr.T("common.notApplied"), 15, id == pick ? Used : Dim, 150));
            }
        }

        private void Remember(string id)
        {
            if (packsBefore.ContainsKey(id)) return;
            packsBefore[id] = new Before(SkinBridge.Rows(id),
                Cards(id).ToDictionary(card => card, SkinBridge.Override));
        }

        private bool HostDecides()
        {
            if (!SkinShare.Following) return false;
            note.Text = HostsChoice;
            return true;
        }

        private void Change(Action change)
        {
            if (HostDecides()) { Draw(); return; }
            Run(() =>
            {
                Remember(group);
                change();
                note.Text = "";
                Draw();
            });
        }

        private void DrawPacks()
        {
            var cards = Cards(group);
            var packs = Packs(SkinBridge.Rows(group));
            var current = cards.Select(card => Applied(card).Mod).ToArray();
            int covered = cards.Count(card => SkinBridge.Options(card).Length > 0);
            var header = new HBoxContainer();
            header.AddChild(Text(Tr.T("skin.packs.title"), 26, Colors.White));
            var count = Text(Tr.T("skin.packs.count", packs.Count(pack => pack.Rows.Any(row => row.Enabled)), cards.Length, covered), 20, Dim);
            count.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            count.HorizontalAlignment = HorizontalAlignment.Right;
            header.AddChild(count);
            content.AddChild(header);
            content.AddChild(Text(Tr.T("skin.packs.order"), 20, Dim));

            for (int i = 0; i < packs.Count; i++)
            {
                var (mod, rows) = packs[i];
                int covers = cards.Count(card => SkinBridge.Options(card).Any(option => Mod(option.Id) == mod));
                int used = current.Count(id => id == mod);
                var status = used > 0 ? (Tr.T("common.applied"), Used)
                    : rows.Any(row => row.Enabled) ? (Tr.T("skin.packs.enabledUnused"), Dim) : (Tr.T("common.notApplied"), Dim);
                content.AddChild(PackRow(packs, i, (Tr.T("skin.packs.detail", covers, used, status.Item1), status.Item2),
                    on => Change(() =>
                    {
                        foreach (var row in rows) SkinBridge.Enable(group, row.Id, on);
                    }),
                    ids => Change(() => SkinBridge.Order(group, ids)),
                    () => Run(() => { focused = mod; Draw(); })));
            }
            var standard = new PanelContainer();
            standard.AddThemeStyleboxOverride("panel", Card(Panel.Darkened(0.2f), 12));
            standard.AddChild(Text(Tr.T("skin.packs.standard", current.Count(id => id == SkinBridge.Base)),
                20, Dim));
            content.AddChild(standard);

            var all = new HBoxContainer();
            all.AddChild(Flat(Tr.T("skin.packs.enableAll"), false, () => Change(() => EnableAll(true)), 22));
            all.AddChild(Flat(Tr.T("skin.packs.disableAll"), false, () => Change(() => EnableAll(false)), 22));
            all.AddChild(Flat(Tr.T("skin.packs.perCard"), true, () => Run(() => { Remember(group); CardList(); }), 22));
            content.AddChild(all);

            var shown = packs.FirstOrDefault(pack => pack.Mod == focused);
            if (shown.Rows == null && packs.Count > 0) shown = packs[0];
            if (shown.Rows == null)
            {
                preview.AddChild(Text(Tr.T("skin.packs.none"), 22, Dim));
                return;
            }
            var ids = shown.Rows.Select(row => row.Id).ToHashSet();
            var samples = cards.Select(card => (Card: card, Option: SkinBridge.Options(card)
                .FirstOrDefault(option => ids.Contains(option.Id)))).Where(sample => sample.Option != null).ToArray();
            var grid = new GridContainer
            {
                Columns = Math.Min(2, Math.Max(1, samples.Length)), SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter
            };
            grid.AddThemeConstantOverride("h_separation", 28);
            grid.AddThemeConstantOverride("v_separation", 20);
            int inUse = samples.Count(sample => Applied(sample.Card).Mod == shown.Mod);
            Preview(grid, shown.Rows[0].Name,
                inUse > 0 ? (Tr.T("skin.packs.inUse", inUse), Used) : (Tr.T("common.notApplied"), Dim));
            preview.AddChild(Centered(Tr.T("skin.packs.source", samples.FirstOrDefault().Option?.Source ?? "-", samples.Length), 18, Dim, 500));
            foreach (var sample in samples.Take(4))
                grid.AddChild(Tile(sample.Card, sample.Option!.Id, 0.55f, null, null));
        }

        private void EnableAll(bool enabled)
        {
            foreach (var row in SkinBridge.Rows(group)) SkinBridge.Enable(group, row.Id, enabled);
        }

        // Moving a MOD moves all its variants together.
        private Control PackRow(List<(string Mod, SkinBridge.Row[] Rows)> packs, int index, (string Text, Color Color) detail,
            Action<bool> toggle, Action<IReadOnlyList<string>> reorder, Action? show)
        {
            var rows = packs[index].Rows;
            bool enabled = rows.Any(row => row.Enabled);
            var box = new PanelContainer { MouseDefaultCursorShape = Control.CursorShape.Drag };
            box.AddThemeStyleboxOverride("panel", Card(enabled ? Lit : Panel, 10));
            var line = new HBoxContainer();
            line.AddThemeConstantOverride("separation", 12);
            box.AddChild(line);
            line.AddChild(Text($"{index + 1}", 22, Dim));
            var check = new CheckBox { ButtonPressed = enabled, TooltipText = Tr.T("skin.packs.use") };
            check.Toggled += on => toggle(on);
            line.AddChild(check);
            var names = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            var name = Text(Short(rows[0].Name), 24, Colors.White);
            name.ClipText = true;
            name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            name.TooltipText = rows[0].Name;
            name.MouseFilter = Control.MouseFilterEnum.Pass;
            names.AddChild(name);
            names.AddChild(Text(detail.Text, 18, detail.Color));
            line.AddChild(names);
            if (show != null) line.AddChild(Flat(Tr.T("skin.preview"), false, show, 20));
            var up = Flat("▲", false, () => Move(index - 1, index), 20);
            up.Disabled = index == 0;
            line.AddChild(up);
            var down = Flat("▼", false, () => Move(index + 1, index), 20);
            down.Disabled = index == packs.Count - 1;
            line.AddChild(down);

            box.SetDragForwarding(
                Callable.From((Vector2 _) =>
                {
                    box.SetDragPreview(Text(Short(rows[0].Name), 24, Gold));
                    return Variant.From(index);
                }),
                Callable.From((Vector2 _, Variant data) => data.VariantType == Variant.Type.Int),
                Callable.From((Vector2 _, Variant data) => Move(index, data.AsInt32())));
            return box;

            void Move(int to, int from)
            {
                if (to < 0 || to >= packs.Count || to == from) return;
                var order = packs.ToList();
                order.RemoveAt(from);
                order.Insert(to, packs[from]);
                reorder(order.SelectMany(pack => pack.Rows.Select(row => row.Id)).ToList());
            }
        }

        // Single cards, shown only when asked for.
        private void CardList()
        {
            var cards = Cards(group);
            var shade = new ColorRect { Color = Back, ZIndex = 5, MouseFilter = Control.MouseFilterEnum.Stop };
            shade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            root.AddChild(shade);
            var margin = new MarginContainer();
            margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            foreach (string side in new[] { "margin_left", "margin_right", "margin_top", "margin_bottom" })
                margin.AddThemeConstantOverride(side, 32);
            shade.AddChild(margin);
            var page = new VBoxContainer();
            page.AddThemeConstantOverride("separation", 12);
            margin.AddChild(page);
            page.AddChild(Text(Tr.T("skin.cards.title", groupName), 32, Gold));

            var bar = new HBoxContainer();
            bar.AddThemeConstantOverride("separation", 12);
            page.AddChild(bar);
            var search = new LineEdit { PlaceholderText = Tr.T("skin.cards.search"), CustomMinimumSize = new Vector2(320, 52) };
            var type = Filter(Tr.T("skin.cards.allTypes"), cards.Select(card => card.Type.ToString()).Distinct());
            var rarity = Filter(Tr.T("skin.cards.allRarities"), cards.Select(card => card.Rarity.ToString()).Distinct());
            var state = Filter(Tr.T("skin.cards.allStates"), [Tr.T("skin.cards.stateOverride"), Tr.T("skin.cards.stateMany"), Tr.T("skin.cards.stateCustom")]);
            foreach (var control in new Control[] { search, type, rarity, state }) bar.AddChild(control);
            var gap = new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            bar.AddChild(gap);
            var scroll = new ScrollContainer
            {
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            var grid = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            int generation = 0;
            grid.AddThemeConstantOverride("h_separation", 14);
            grid.AddThemeConstantOverride("v_separation", 10);
            bar.AddChild(Flat(Tr.T("skin.cards.clearAll"), false, () => Run(() =>
            {
                if (HostDecides()) return;
                foreach (var card in cards.Where(card => SkinBridge.Override(card) != SkinBridge.Inherit))
                    SkinBridge.Pick(card, SkinBridge.Inherit);
                Fill();
            }), 22));
            bar.AddChild(Flat(Tr.T("skin.cards.toPacks"), true, () => Run(() => { shade.QueueFree(); Draw(); }), 22));
            scroll.AddChild(grid);
            page.AddChild(scroll);

            void Fill()
            {
                Clear(grid);
                var found = cards.Where(card =>
                    (search.Text.Length == 0 || card.Title.Contains(search.Text, StringComparison.OrdinalIgnoreCase)) &&
                    (type.Selected == 0 || card.Type.ToString() == type.GetItemText(type.Selected)) &&
                    (rarity.Selected == 0 || card.Rarity.ToString() == rarity.GetItemText(rarity.Selected)) &&
                    state.Selected switch
                    {
                        1 => SkinBridge.Override(card) != SkinBridge.Inherit,
                        2 => SkinBridge.Options(card).Length > 1,
                        3 => SkinBridge.Current(card) != SkinBridge.Base,
                        _ => true
                    }).ToArray();
                Batch(found, 0, ++generation);
            }

            // A few cards per frame, so hundreds of them do not freeze the screen.
            void Batch(CardModel[] found, int from, int mine)
            {
                if (mine != generation || !GodotObject.IsInstanceValid(grid) || !grid.IsInsideTree()) return;
                foreach (var card in found.Skip(from).Take(10))
                    Run(() =>
                    {
                        string current = SkinBridge.Current(card);
                        var options = SkinBridge.Options(card);
                        var applied = Applied(card);
                        string mark = SkinBridge.Override(card) == SkinBridge.Inherit ? "" : "★ ";
                        grid.AddChild(Tile(card, current, 0.55f, (mark + applied.Name, Tr.T("skin.cards.candidates", options.Length + 1),
                                applied.Mod == SkinBridge.Base ? Dim : Colors.White),
                            () => Run(() => Choose(shade, card, Fill))));
                    });
                if (from + 10 < found.Length)
                    Callable.From(() => Batch(found, from + 10, mine)).CallDeferred();
            }

            search.TextChanged += _ => Fill();
            type.ItemSelected += _ => Fill();
            rarity.ItemSelected += _ => Fill();
            state.ItemSelected += _ => Fill();
            Fill();

            static OptionButton Filter(string first, IEnumerable<string> rest)
            {
                var button = new OptionButton { CustomMinimumSize = new Vector2(240, 52) };
                foreach (string look in new[] { "normal", "hover", "pressed", "focus" })
                    button.AddThemeStyleboxOverride(look, Card(look == "hover" ? Lit : Panel, 10));
                button.AddItem(first);
                foreach (string item in rest) button.AddItem(item);
                return button;
            }
        }

        private void Choose(Control over, CardModel card, Action changed)
        {
            var shade = new ColorRect { Color = new Color(0, 0, 0, 0.9f), ZIndex = 5 };
            shade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            over.AddChild(shade);
            var center = new CenterContainer();
            center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            shade.AddChild(center);
            var column = new VBoxContainer();
            column.AddThemeConstantOverride("separation", 20);
            center.AddChild(column);
            var scroll = new ScrollContainer
            {
                VerticalScrollMode = ScrollContainer.ScrollMode.Disabled,
                CustomMinimumSize = new Vector2(Math.Min(root.Size.X - 120, 1700), 420)
            };
            column.AddChild(scroll);
            var row = new HBoxContainer
            {
                Alignment = BoxContainer.AlignmentMode.Center, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            row.AddThemeConstantOverride("separation", 24);
            scroll.AddChild(row);

            string chosen = SkinBridge.Override(card);
            void Pick(string id) => Run(() =>
            {
                if (HostDecides()) { shade.QueueFree(); return; }
                SkinBridge.Pick(card, id);
                shade.QueueFree();
                changed();
            });
            string inUse = SkinBridge.Current(card);
            foreach (var (id, name) in SkinBridge.Options(card).Select(option => (option.Id, option.Name))
                         .Prepend((SkinBridge.Base, Tr.T("skin.standard"))))
                row.AddChild(Tile(card, id, 0.8f, (Short(name), id == inUse ? Tr.T("common.applied") : Tr.T("common.notApplied"),
                    id == inUse ? Used : Colors.White), () => Pick(id)));

            var footer = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
            footer.AddThemeConstantOverride("separation", 20);
            column.AddChild(footer);
            footer.AddChild(Flat(chosen == SkinBridge.Inherit ? Tr.T("skin.cards.autoOn") : Tr.T("skin.cards.auto"),
                chosen == SkinBridge.Inherit, () => Pick(SkinBridge.Inherit)));
            footer.AddChild(Flat(Tr.T("skin.cards.cancel"), false, shade.QueueFree));
        }

        private void ConfirmStandard()
        {
            if (HostDecides()) return;
            Run(() =>
            {
                EndTrial();
                if (enemyCategory is { } category)
                {
                    RememberEnemies(category);
                    foreach (var row in SkinBridge.EnemyRows(category)) SkinBridge.EnableEnemy(category, row.Id, false);
                    foreach (string id in SkinBridge.EnemyCategories().First(entry => entry.Id == category).Enemies
                                 .Where(id => SkinBridge.EnemyPick(id) != SkinBridge.Follow))
                        SkinBridge.SetCharacterSkin(id, SkinBridge.Follow);
                    Draw();
                    note.Text = Tr.T("skin.reset.doneEnemies", groupName);
                    return;
                }
                Remember(group);
                EnableAll(false);
                foreach (var card in Cards(group).Where(card => SkinBridge.Override(card) != SkinBridge.Inherit))
                    SkinBridge.Pick(card, SkinBridge.Inherit);
                if (character != null)
                {
                    skinsBefore.TryAdd(group, SkinBridge.CharacterSkin(group));
                    SkinBridge.SetCharacterSkin(group, SkinBridge.Base);
                }
                Draw();
                note.Text = Tr.T("skin.reset.done", groupName);
            });
        }
        public void Revert()
        {
            EndTrial();
            foreach (var (id, before) in packsBefore)
            {
                SkinBridge.Order(id, before.Rows.Select(row => row.Id).ToList());
                var now = SkinBridge.Rows(id).ToDictionary(row => row.Id, row => row.Enabled);
                foreach (var row in before.Rows.Where(row => now.GetValueOrDefault(row.Id) != row.Enabled))
                    SkinBridge.Enable(id, row.Id, row.Enabled);
                foreach (var (card, pick) in before.Picks.Where(entry => SkinBridge.Override(entry.Key) != entry.Value))
                    SkinBridge.Pick(card, pick);
            }
            foreach (var (id, skin) in skinsBefore)
                SkinBridge.SetCharacterSkin(id, skin);
            foreach (var (category, before) in enemiesBefore)
            {
                SkinBridge.OrderEnemy(category, before.Rows.Select(row => row.Id).ToList());
                var now = SkinBridge.EnemyRows(category).ToDictionary(row => row.Id, row => row.Enabled);
                foreach (var row in before.Rows.Where(row => now.GetValueOrDefault(row.Id) != row.Enabled))
                    SkinBridge.EnableEnemy(category, row.Id, row.Enabled);
                foreach (var (id, pick) in before.Picks.Where(entry => SkinBridge.EnemyPick(entry.Key) != entry.Value))
                    SkinBridge.SetCharacterSkin(id, pick);
            }
        }
        private static Control Tile(CardModel card, string selection, float scale,
            (string Name, string Extra, Color Color)? label, Action? pressed)
        {
            var size = NCard.defaultSize * scale;
            var box = new VBoxContainer();
            box.AddThemeConstantOverride("separation", 2);
            var button = new Button { Flat = true, CustomMinimumSize = size, TooltipText = card.Title };
            button.SetMeta("dps_card", card.Id.Entry);
            if (pressed != null) button.Pressed += pressed;
            box.AddChild(button);
            if (label is { } shown)
            {
                var line = new HBoxContainer { CustomMinimumSize = new Vector2(size.X, 0) };
                var name = Text(shown.Name, 16, shown.Color);
                name.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                name.ClipText = true;
                name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                name.TooltipText = shown.Name;
                name.MouseFilter = Control.MouseFilterEnum.Pass;
                line.AddChild(name);
                line.AddChild(Text(shown.Extra, 14, Dim));
                box.AddChild(line);
            }
            // The card needs to be in the tree before it can draw itself.
            button.Ready += () =>
            {
                try
                {
                    SkinBridge.Preview(card, selection, () =>
                    {
                        var node = NCard.Create(card, ModelVisibility.Visible)!;
                        button.AddChild(node);
                        node.Position = size / 2;
                        node.Scale = Vector2.One * scale;
                        node.UpdateVisuals(PileType.None, CardPreviewMode.Normal);
                        Ignore(node);
                    });
                }
                catch (Exception error) { GD.PushWarning($"[DPS SkinChanger] card preview {card.Id}: {error}"); }
            };
            return box;

            static void Ignore(Node node)
            {
                if (node is Control control) control.MouseFilter = Control.MouseFilterEnum.Ignore;
                foreach (var child in node.GetChildren()) Ignore(child);
            }
        }
}
