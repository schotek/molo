namespace Molo.Tabs;

public enum Direction { Left, Right, Up, Down }

public readonly record struct Area(double X, double Y, double Width, double Height) {
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

// Where a pane goes, as fractions of the window's terminal area.
public sealed record PlacedPane(int Id, string Host, string Name, Area Area, bool Shown, bool Focused, bool Alone, bool Files, string Tunnel, bool Live);
public sealed record PlacedDivider(int Id, bool SideBySide, double Ratio, Area Area);
public sealed record TabInfo(int Id, string Host, string Name, bool Live, bool Files, string Tunnel);

// The open terminals: tabs, and how each tab is split. It knows where every
// terminal goes and nothing about what runs in one beyond whether it still
// does. As workspace.cpp on Linux.
public sealed class Workspace {
    sealed class Pane {
        public int Id;
        public string Host = "", Name = "", Tunnel = "";
        public bool Live = true, Files;
    }
    sealed class Node {
        public int Id, Pane;
        public bool SideBySide = true;
        public double Ratio = 0.5;
        public Node? First, Second;
    }
    sealed class Tab {
        public int Id, Focused;
        public Node Root = null!;
    }

    readonly List<Tab> tabs = [];
    readonly Dictionary<int, Pane> panes = [];
    int current = -1, nextId = 1;

    public event Action? Changed;

    public IReadOnlyList<PlacedPane> Panes { get; private set; } = [];
    public IReadOnlyList<PlacedDivider> Dividers { get; private set; } = [];

    public int CurrentTab {
        get => current;
        set {
            if (value < 0 || value >= tabs.Count || value == current)
                return;
            current = value;
            Update();
        }
    }
    public int FocusedPane => current < 0 ? 0 : tabs[current].Focused;
    public string FocusedHost => panes.TryGetValue(FocusedPane, out var p) ? p.Host : "";
    public string FocusedName => panes.TryGetValue(FocusedPane, out var p) ? p.Name : "";
    public int LiveCount => panes.Values.Count(p => p.Live);

    public IReadOnlyList<TabInfo> Tabs => tabs.Select((t, i) => {
        var pane = panes[t.Focused];
        return new TabInfo(t.Id, pane.Host, pane.Name, LiveIn(i) > 0, pane.Files, pane.Tunnel);
    }).ToList();

    // Host id to name, for the hosts with a live terminal.
    public IReadOnlyDictionary<string, string> LiveHosts {
        get {
            var hosts = new Dictionary<string, string>();
            foreach (var p in panes.Values.OrderBy(p => p.Id))
                if (p.Live && !p.Files)
                    hosts.TryAdd(p.Host, p.Name);
            return hosts;
        }
    }

    Node Leaf(string host, string name) {
        var node = new Node { Pane = nextId++ };
        panes[node.Pane] = new Pane { Id = node.Pane, Host = host, Name = name };
        return node;
    }

    static int FirstPane(Node node) => node.Pane != 0 ? node.Pane : FirstPane(node.First!);

    static void Place(Node node, Area area, List<(int Pane, Area Area)> placed, List<PlacedDivider>? dividers) {
        if (node.Pane != 0) {
            placed.Add((node.Pane, area));
            return;
        }
        Area first, second;
        if (node.SideBySide) {
            first = area with { Width = area.Width * node.Ratio };
            second = area with { X = first.Right, Width = area.Right - first.Right };
        } else {
            first = area with { Height = area.Height * node.Ratio };
            second = area with { Y = first.Bottom, Height = area.Bottom - first.Bottom };
        }
        dividers?.Add(new PlacedDivider(node.Id, node.SideBySide, node.Ratio, area));
        Place(node.First!, first, placed, dividers);
        Place(node.Second!, second, placed, dividers);
    }

    static List<(int Pane, Area Area)> Placed(Tab tab) {
        var placed = new List<(int, Area)>();
        Place(tab.Root, new Area(0, 0, 1, 1), placed, null);
        return placed;
    }

    int TabOf(int pane) => tabs.FindIndex(t => Placed(t).Any(p => p.Pane == pane));

    void Update() {
        var all = new List<PlacedPane>();
        var dividers = new List<PlacedDivider>();
        for (var i = 0; i < tabs.Count; i++) {
            var shown = i == current;
            var placed = new List<(int Pane, Area Area)>();
            Place(tabs[i].Root, new Area(0, 0, 1, 1), placed, shown ? dividers : null);
            foreach (var (id, area) in placed) {
                var p = panes[id];
                all.Add(new PlacedPane(id, p.Host, p.Name, area, shown, shown && id == tabs[i].Focused, placed.Count == 1, p.Files, p.Tunnel, p.Live));
            }
        }
        Panes = all;
        Dividers = dividers;
        Changed?.Invoke();
    }

    public int LiveIn(int tab) => tab < 0 || tab >= tabs.Count ? 0 : Placed(tabs[tab]).Count(p => panes[p.Pane].Live);

    // Whether files are being transferred in the tab, or with -1 in any.
    public bool TransfersIn(int tab) => panes.Values.Any(p => p.Files && p.Live && (tab < 0 || TabOf(p.Id) == tab));

    public void OpenTab(string host, string name) => Open(host, name, false, "");

    void Open(string host, string name, bool files, string tunnel) {
        var tab = new Tab { Id = nextId++, Root = Leaf(host, name) };
        tab.Focused = tab.Root.Pane;
        var pane = panes[tab.Focused];
        pane.Files = files;
        pane.Tunnel = tunnel;
        pane.Live = !files && tunnel.Length == 0;
        tabs.Add(tab);
        current = tabs.Count - 1;
        Update();
    }

    // Brings a terminal of the host to the front, or opens one.
    public void Show(string host, string name) => Bring(host, name, false, "");
    public void ShowFiles(string host, string name) => Bring(host, name, true, "");
    public void ShowTunnel(string tunnel, string name) => Bring("", name, false, tunnel);

    public void CloseTunnel(string tunnel) {
        foreach (var id in panes.Keys.ToList())
            if (tunnel.Length > 0 && panes.TryGetValue(id, out var p) && p.Tunnel == tunnel)
                ClosePane(id);
    }

    void Bring(string host, string name, bool files, string tunnel) {
        bool Wanted(Pane p) => p.Host == host && p.Files == files && p.Tunnel == tunnel;
        // The focused one first, then the lowest id, so it is always the same one.
        if (current >= 0 && Wanted(panes[FocusedPane]))
            return;
        foreach (var id in panes.Keys.Order())
            if (Wanted(panes[id])) {
                FocusPane(id);
                return;
            }
        Open(host, name, files, tunnel);
    }

    // Splits the focused terminal and puts the host in the new half.
    public void Split(string host, string name, bool sideBySide) {
        if (current < 0) {
            OpenTab(host, name);
            return;
        }
        var tab = tabs[current];
        var node = new Node { Id = nextId++, SideBySide = sideBySide };
        var leaf = Leaf(host, name);
        tab.Root = Replace(tab.Root, tab.Focused, old => {
            node.First = old;
            node.Second = leaf;
            return node;
        });
        tab.Focused = leaf.Pane;
        Update();
    }

    static Node Replace(Node node, int pane, Func<Node, Node> with) {
        if (node.Pane != 0)
            return node.Pane == pane ? with(node) : node;
        node.First = Replace(node.First!, pane, with);
        node.Second = Replace(node.Second!, pane, with);
        return node;
    }

    // Takes the pane out of a split, whose other half then fills the space.
    static Node Detach(Node node, int pane, ref int neighbour) {
        if (node.Pane != 0)
            return node;
        if (node.First!.Pane == pane) {
            neighbour = FirstPane(node.Second!);
            return node.Second!;
        }
        if (node.Second!.Pane == pane) {
            neighbour = FirstPane(node.First);
            return node.First;
        }
        node.First = Detach(node.First, pane, ref neighbour);
        node.Second = Detach(node.Second, pane, ref neighbour);
        return node;
    }

    public void ClosePane(int pane) {
        var index = TabOf(pane);
        if (index < 0)
            return;
        var tab = tabs[index];
        if (tab.Root.Pane == pane) {
            CloseTab(index);
            return;
        }
        var neighbour = 0;
        tab.Root = Detach(tab.Root, pane, ref neighbour);
        panes.Remove(pane);
        if (tab.Focused == pane)
            tab.Focused = neighbour;
        Update();
    }

    public void CloseTab(int index) {
        if (index < 0 || index >= tabs.Count)
            return;
        foreach (var (pane, _) in Placed(tabs[index]))
            panes.Remove(pane);
        tabs.RemoveAt(index);
        if (index < current || current == tabs.Count)
            current--;
        Update();
    }

    public void FocusPane(int pane) {
        var index = TabOf(pane);
        if (index < 0 || (index == current && FocusedPane == pane))
            return;
        tabs[index].Focused = pane;
        current = index;
        Update();
    }

    public void MoveFocus(Direction direction) {
        if (current < 0)
            return;
        var placed = Placed(tabs[current]);
        var from = placed.First(p => p.Pane == FocusedPane).Area;
        // The nearest terminal that way which shares some of the edge, and of
        // those the one that shares the most.
        const double slack = 1e-6;
        int best = 0;
        double bestDistance = 2, bestShared = 0;
        foreach (var (pane, to) in placed) {
            var distance = direction switch {
                Direction.Left => from.X - to.Right,
                Direction.Right => to.X - from.Right,
                Direction.Up => from.Y - to.Bottom,
                _ => to.Y - from.Bottom,
            };
            var shared = direction is Direction.Left or Direction.Right
                ? Math.Min(from.Bottom, to.Bottom) - Math.Max(from.Y, to.Y)
                : Math.Min(from.Right, to.Right) - Math.Max(from.X, to.X);
            if (pane == FocusedPane || distance < -slack || shared <= slack)
                continue;
            if (distance < bestDistance - slack || (distance < bestDistance + slack && shared > bestShared + slack)) {
                best = pane;
                bestDistance = distance;
                bestShared = shared;
            }
        }
        if (best != 0)
            FocusPane(best);
    }

    public void StepTab(int by) {
        if (tabs.Count > 1)
            CurrentTab = ((current + by) % tabs.Count + tabs.Count) % tabs.Count;
    }

    public void SetRatio(int divider, double ratio) {
        if (current < 0)
            return;
        var node = Find(tabs[current].Root, divider);
        if (node == null)
            return;
        node.Ratio = Math.Clamp(ratio, 0.1, 0.9);
        Update();
    }

    static Node? Find(Node node, int id) => node.Pane != 0 ? null : node.Id == id ? node : Find(node.First!, id) ?? Find(node.Second!, id);

    public void SetLive(int pane, bool live) {
        if (!panes.TryGetValue(pane, out var p) || p.Live == live)
            return;
        p.Live = live;
        Update();
    }
}
