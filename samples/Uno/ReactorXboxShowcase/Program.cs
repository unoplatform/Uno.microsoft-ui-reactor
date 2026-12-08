using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Charting;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using static Microsoft.UI.Reactor.Charting.Charts;
using static Microsoft.UI.Reactor.Factories;

// Xbox showcase: one full-screen Reactor component.
// Autoplay: launch with `demo=1` (command line, or SHOWCASE_ARGS set by the UWP head from launch-arguments.txt).
ReactorApp.Run<Showcase>("Reactor Showcase", width: 1280, height: 720);

record Item(string Id, string Text, string Color, bool Done, int Born, int Die);

record Point(double X, double Y);

record Model(
    int Ms,
    int Count,
    int Accent,
    int NextId,
    IReadOnlyList<Item> Items,
    double[] Series,
    int Seed,
    bool Paused,
    string Caption,
    int Highlight,
    int HighlightAt,
    int BumpAt,
    double Disp)
{
    public static Model Initial { get; } = new(0, 0, 0, 1, [], Showcase.Wave(0), 0, false, "", -1, -10000, -10000, 0);
}

class Showcase : Component
{
    // Design canvas. A Viewbox scales it to the window, so 1080p at 1x and 2x both fill the screen.
    const double W = 1280, H = 720;

    static readonly string[] Accents = ["#8B7CFF", "#22D3EE", "#34D399", "#F472B6", "#FBBF24"];
    static readonly string[] Tasks =
    [
        "Ship it to Xbox", "Write less XAML", "Reconcile all the things", "Hot reload a hook",
        "Wire up the gamepad", "Tune a spring", "Render on Skia", "Delete a ViewModel",
        "Compose a component", "Stay declarative",
    ];

    static readonly bool Demo = IsDemo();

    static bool IsDemo()
    {
        var all = string.Join(' ', Environment.GetCommandLineArgs().Skip(1)) + " " + Environment.GetEnvironmentVariable("SHOWCASE_ARGS");
        return all.Contains("demo=1", StringComparison.OrdinalIgnoreCase) || all.Contains("--demo", StringComparison.OrdinalIgnoreCase);
    }

    // ── Live data ───────────────────────────────────────────────────

    public static double[] Wave(int seed)
    {
        var ys = new double[28];
        for (var i = 0; i < ys.Length; i++)
        {
            ys[i] = Sample(seed + i);
        }

        return ys;
    }

    static double Sample(int n) => 55 + 28 * Math.Sin(n * 0.32) + 12 * Math.Sin(n * 1.1 + 1) + 6 * Math.Sin(n * 2.7);

    // ── Actions ─────────────────────────────────────────────────────

    const int AddBtn = 0, DoneBtn = 1, PlusBtn = 2, ColorBtn = 3, PauseBtn = 4;

    static Model AddTask(Model m)
    {
        var text = Tasks[(m.NextId - 1) % Tasks.Length];
        var item = new Item($"t{m.NextId}", text, Accents[(m.NextId - 1) % Accents.Length], false, m.Ms, -1);
        var items = m.Items.ToList();
        // Past five rows the oldest fades out first (Tick removes it afterwards).
        if (items.Count(i => i.Die < 0) >= 5)
        {
            var oldest = items.First(i => i.Die < 0);
            items[items.IndexOf(oldest)] = oldest with { Die = m.Ms };
        }

        items.Add(item);
        return m with { Items = items.ToArray(), NextId = m.NextId + 1 };
    }

    static Model CompleteNext(Model m)
    {
        var first = m.Items.FirstOrDefault(i => !i.Done && i.Die < 0);
        return first is null ? m : m with { Items = m.Items.Select(i => i == first ? i with { Done = true } : i).ToArray() };
    }

    static Model Bump(Model m) => m with { Count = m.Count + 1, BumpAt = m.Ms };

    static Model NextAccent(Model m) => m with { Accent = (m.Accent + 1) % Accents.Length };

    static Model TogglePause(Model m) => m with { Paused = !m.Paused };

    // ── Autoplay script (one loop ≈ 44 s) ───────────────────────────

    const int LoopMs = 44000;

    record Step(int At, string Caption, int Button, Func<Model, Model> Act);

    static readonly Step[] Script =
    [
        new(0, "State lives in the component", -1, m => Model.Initial with { Seed = m.Seed, Series = m.Series, Caption = "State lives in the component" }),
        new(2000, "Add a task: the list animates in", AddBtn, AddTask),
        new(3500, "", AddBtn, AddTask),
        new(5000, "", AddBtn, AddTask),
        new(6500, "", AddBtn, AddTask),
        new(8500, "Click: state changes, UI follows", PlusBtn, Bump),
        new(9300, "", PlusBtn, Bump),
        new(10100, "", PlusBtn, Bump),
        new(10900, "", PlusBtn, Bump),
        new(11700, "", PlusBtn, Bump),
        new(14000, "Complete tasks", DoneBtn, CompleteNext),
        new(15500, "", DoneBtn, CompleteNext),
        new(17000, "", DoneBtn, CompleteNext),
        new(19500, "Re-theme with one value", ColorBtn, NextAccent),
        new(21000, "", ColorBtn, NextAccent),
        new(22500, "", ColorBtn, NextAccent),
        new(25000, "Pause the live data", PauseBtn, TogglePause),
        new(28000, "...and resume", PauseBtn, TogglePause),
        new(30500, "More tasks, same component", AddBtn, AddTask),
        new(32000, "", AddBtn, AddTask),
        new(33500, "", AddBtn, AddTask),
        new(35500, "", PlusBtn, Bump),
        new(36300, "", PlusBtn, Bump),
        new(38000, "", ColorBtn, NextAccent),
        new(40000, "Declarative C# for WinUI 3", -1, m => m),
    ];

    // Ticks every 100 ms. The Uno compositor can't run implicit animations or enter transitions yet,
    // so motion is driven from here: entrance, fade-out, pulse and bar easing are plain functions of Ms.
    const int TickMs = 100;

    static Model Tick(Model m, out bool changed)
    {
        var prev = m.Ms;
        var next = m with { Ms = prev + TickMs };
        changed = false;

        if (Demo && next.Ms >= LoopMs)
        {
            next = next with { Ms = 0 };
            prev = -1;
        }

        // Live data and the clock.
        if (next.Ms % 800 == 0 && !next.Paused)
        {
            var seed = next.Seed + 1;
            next = next with { Seed = seed, Series = [.. next.Series.Skip(1), Sample(seed + 27)] };
            changed = true;
        }

        if (next.Ms % 500 == 0)
        {
            changed = true;
        }

        if (Demo)
        {
            foreach (var step in Script.Where(s => s.At > prev && s.At <= next.Ms))
            {
                next = step.Act(next);
                next = next with
                {
                    Caption = step.Caption.Length > 0 ? step.Caption : next.Caption,
                    Highlight = step.Button,
                    HighlightAt = next.Ms,
                };
                changed = true;
            }
        }

        // Fade-outs finish: drop the rows.
        if (next.Items.Any(i => i.Die >= 0 && next.Ms - i.Die > FadeMs))
        {
            next = next with { Items = next.Items.Where(i => i.Die < 0 || next.Ms - i.Die <= FadeMs).ToArray() };
            changed = true;
        }

        // Anything still moving needs a frame.
        var target = (next.Count % 10) / 10.0;
        var disp = Math.Abs(target - next.Disp) < 0.005 ? target : next.Disp + (target - next.Disp) * 0.25;
        if (disp != next.Disp)
        {
            next = next with { Disp = disp };
            changed = true;
        }

        if (next.Items.Any(i => next.Ms - i.Born < EnterMs || (i.Die >= 0 && next.Ms - i.Die <= FadeMs))
            || next.Ms - next.BumpAt < PulseMs
            || next.Ms - next.HighlightAt < HighlightMs + 200)
        {
            changed = true;
        }

        return next;
    }

    const int EnterMs = 450, FadeMs = 350, PulseMs = 400, HighlightMs = 700;

    static double EaseOut(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);

    // ── Render ──────────────────────────────────────────────────────

    public override Element Render()
    {
        var (m, setModel) = UseState(Model.Initial);
        var live = UseRef(Model.Initial);

        void Update(Func<Model, Model> f)
        {
            live.Current = f(live.Current);
            setModel(live.Current);
        }

        void OnTick()
        {
            live.Current = Tick(live.Current, out var changed);
            if (changed)
            {
                setModel(live.Current);
            }
        }

        UseEffect(() =>
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TickMs) };
            timer.Tick += (_, _) => OnTick();
            timer.Start();
            return () => timer.Stop();
        }, "once");

        var accent = Accents[m.Accent];
        var highlight = m.Ms - m.HighlightAt < HighlightMs ? m.Highlight : -1;

        return Grid(
            [GridSize.Star()], [GridSize.Star()],
            Viewbox(
                Grid(
                    [GridSize.Star()], [GridSize.Auto, GridSize.Star(), GridSize.Auto],
                    Header(m, accent).Grid(row: 0),
                    Body(m, accent, Update).Grid(row: 1),
                    Footer(m, accent, highlight, Update).Grid(row: 2)
                )
                .Width(W).Height(H)
                // Title safe area: keep clear of the TV's overscan.
                .Padding(56, 34, 56, 34)
            )
        ).Background("#0A0F1F");
    }

    // ── Header ──────────────────────────────────────────────────────

    static Element Header(Model m, string accent) =>
        Grid(
            [GridSize.Star(), GridSize.Auto], [GridSize.Auto],
            VStack(4,
                TextBlock("Built with Reactor: declarative C# for WinUI 3").FontSize(36).Bold().Foreground("#FFFFFF"),
                TextBlock("One component, plain state, no XAML. Running on Uno Platform.").FontSize(18).Foreground("#94A3C4")
            ).Grid(column: 0),
            HStack(12,
                Border(Empty()).Width(14).Height(14).CornerRadius(7).Background(accent).Opacity(m.Ms % 1000 < 500 ? 1.0 : 0.3).VAlign(VerticalAlignment.Center),
                TextBlock(DateTime.Now.ToString("HH:mm:ss")).FontSize(34).SemiBold().Foreground("#FFFFFF")
            ).VAlign(VerticalAlignment.Center).Grid(column: 1)
        ).Margin(0, 0, 0, 20);

    // ── Body: three cards ───────────────────────────────────────────

    static Element Body(Model m, string accent, Action<Func<Model, Model>> update) =>
        Grid(
            [GridSize.Star(1), GridSize.Star(1.3), GridSize.Star(1.5)], [GridSize.Star()],
            CounterCard(m, accent, update).Margin(0, 0, 10, 0).Grid(column: 0),
            TasksCard(m, accent).Margin(10, 0, 10, 0).Grid(column: 1),
            LiveCard(m, accent).Margin(10, 0, 0, 0).Grid(column: 2)
        );

    static Element Card(string title, string accent, Element content) =>
        Border(
            VStack(14,
                TextBlock(title.ToUpperInvariant()).FontSize(15).SemiBold().Foreground(accent),
                content
            )
        )
        .Background("#141B33")
        .WithBorder("#232C4D", 1)
        .CornerRadius(20)
        .Padding(24, 20)
        .VAlign(VerticalAlignment.Stretch);

    static Element CounterCard(Model m, string accent, Action<Func<Model, Model>> update)
    {
        var pulse = 1 - EaseOut((m.Ms - m.BumpAt) / (double)PulseMs);
        var bar = Math.Clamp(m.Disp, 0.001, 1);
        return Card("State", accent,
            VStack(10,
                TextBlock(m.Count.ToString())
                    .FontSize(110 + 36 * pulse).Bold().Foreground(accent)
                    .HAlign(HorizontalAlignment.Center)
                    .Height(170).VAlign(VerticalAlignment.Center),
                TextBlock(m.Count == 1 ? "click" : "clicks").FontSize(20).Foreground("#94A3C4").HAlign(HorizontalAlignment.Center),
                Grid(
                    [GridSize.Star(bar), GridSize.Star(1.001 - bar)], [GridSize.Auto],
                    Border(Empty()).Height(10).CornerRadius(5).Background(accent).Grid(column: 0),
                    Border(Empty()).Height(10).CornerRadius(5).Background("#232C4D").Grid(column: 1)
                ).Margin(0, 10, 0, 0),
                HStack(12,
                    Button("-", () => update(x => x with { Count = Math.Max(0, x.Count - 1) })).FontSize(30).Width(90).Height(64),
                    Button("+", () => update(Bump)).FontSize(30).Width(90).Height(64)
                ).HAlign(HorizontalAlignment.Center).Margin(0, 10, 0, 0)
            )
        );
    }

    static Element TasksCard(Model m, string accent)
    {
        var open = m.Items.Count(i => !i.Done && i.Die < 0);
        return Card($"Tasks · {open} open", accent,
            m.Items.Count == 0
                ? TextBlock("Nothing yet. Press Add task.").FontSize(20).Foreground("#64709A").Margin(0, 30, 0, 0)
                : VStack(10, m.Items.Select(i => TaskRow(i, m.Ms)).ToArray<Element?>()));
    }

    static Element TaskRow(Item item, int now)
    {
        var enter = EaseOut((now - item.Born) / (double)EnterMs);
        var exit = item.Die >= 0 ? 1 - EaseOut((now - item.Die) / (double)FadeMs) : 1;
        return Border(
            HStack(14,
                Border(Empty())
                    .Width(18).Height(18).CornerRadius(9)
                    .Background(item.Done ? item.Color : "#00000000")
                    .WithBorder(item.Color, 3)
                    .VAlign(VerticalAlignment.Center),
                TextBlock(item.Text).FontSize(20)
                    .Foreground(item.Done ? "#64709A" : "#FFFFFF")
                    .Set(t =>
                    {
                        if (item.Done)
                        {
                            t.TextDecorations = global::Windows.UI.Text.TextDecorations.Strikethrough;
                        }
                    })
                    .VAlign(VerticalAlignment.Center)
            )
        )
        .Background(item.Done ? "#161E3A" : "#1B2444")
        .CornerRadius(12)
        .Padding(16, 12)
        .Opacity(enter * exit)
        .Margin(120 * (1 - enter), 0, 0, 0)
        .WithKey(item.Id);
    }

    static Element LiveCard(Model m, string accent)
    {
        var points = m.Series.Select((y, i) => new Point(i, y)).ToArray();
        var last = m.Series[^1];
        return Card(m.Paused ? "Live data · paused" : "Live data", accent,
            VStack(8,
                HStack(10,
                    TextBlock($"{last:0}").FontSize(56).Bold().Foreground("#FFFFFF"),
                    TextBlock("req/s").FontSize(20).Foreground("#94A3C4").VAlign(VerticalAlignment.Bottom).Margin(0, 0, 0, 10)
                ),
                LineChart(points, p => p.X, p => p.Y)
                    .Width(440).Height(300)
                    .Stroke(accent).StrokeWidth(4)
            ));
    }

    // ── Footer: big buttons + autoplay caption ──────────────────────

    static Element Footer(Model m, string accent, int highlight, Action<Func<Model, Model>> update) =>
        Grid(
            [GridSize.Auto, GridSize.Star()], [GridSize.Auto],
            HStack(14,
                BigButton("Add task", AddBtn, highlight, accent, () => update(AddTask)),
                BigButton("Complete next", DoneBtn, highlight, accent, () => update(CompleteNext)),
                BigButton("Re-theme", ColorBtn, highlight, accent, () => update(NextAccent)),
                BigButton(m.Paused ? "Resume data" : "Pause data", PauseBtn, highlight, accent, () => update(TogglePause))
            ).Grid(column: 0),
            TextBlock(Demo ? m.Caption : "")
                .FontSize(22).Foreground(accent).SemiBold()
                .HAlign(HorizontalAlignment.Right).VAlign(VerticalAlignment.Center)
                .Grid(column: 1)
        ).Margin(0, 20, 0, 0);

    // The autoplay can't press real buttons, so it lights one up like a focused, pressed button.
    static Element BigButton(string label, int id, int highlight, string accent, Action onClick)
    {
        var lit = highlight == id;
        return Button(label, onClick)
            .FontSize(24).Set(b => b.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold)
            .Padding(30, 0).Height(72)
            .Background(lit ? accent : "#1B2444")
            .Foreground(lit ? "#0A0F1F" : "#FFFFFF")
            // Constant thickness: only the brush changes, so lighting a button never moves its neighbours.
            .Set(b => b.BorderThickness = new Thickness(4))
            .Set(b => b.BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(lit ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Transparent));
    }
}
