// Reads play sessions from Roblox's own log files and keeps a permanent history.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace RobloxHours
{
    public class Session
    {
        public DateTime Start, End;   // UTC
        public long Place, Universe;
        public bool Live;
        public string Key { get { return Start.Ticks + ":" + Place; } }
    }

    public class Game
    {
        public long Id;
        public string Name = "", Creator = "", Icon = "";
        public DateTime Fetched;
    }

    public struct Span
    {
        public DateTime A, B;
        public Span(DateTime a, DateTime b) { A = a; B = b; }
    }

    public static class LogReader
    {
        static readonly Regex Join = new Regex(@"\[FLog::Output\] ! Joining game '[0-9a-fA-F-]+' place (\d+) at", RegexOptions.Compiled);
        static readonly Regex Uni = new Regex(@"universeid:(\d+)", RegexOptions.Compiled);
        static readonly TimeSpan SleepGap = TimeSpan.FromMinutes(20);

        public static List<Session> Parse(TextReader reader, bool stillOpen, DateTime now)
        {
            var found = new List<Session>();
            Session cur = null;
            DateTime last = DateTime.MinValue, gapFrom = DateTime.MinValue, gapTo = DateTime.MinValue;

            Action<DateTime, bool> close = delegate(DateTime t, bool lostConnection)
            {
                if (cur == null) return;
                // A long silence and then a lost connection means the PC was asleep. Leaving normally does not.
                bool slept = lostConnection && gapTo != DateTime.MinValue && gapFrom >= cur.Start && t - gapTo < TimeSpan.FromMinutes(2);
                cur.End = slept ? gapFrom : t;
                if (cur.End - cur.Start >= TimeSpan.FromSeconds(1)) found.Add(cur);
                cur = null;
            };

            string line;
            while ((line = reader.ReadLine()) != null)
            {
                DateTime t;
                if (line.Length < 24 || line[10] != 'T' ||
                    !DateTime.TryParseExact(line.Substring(0, 24), "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out t)) continue;
                if (last != DateTime.MinValue && t - last > SleepGap) { gapFrom = last; gapTo = t; }
                if (t > last) last = t;

                if (line.Contains("! Joining game"))
                {
                    var m = Join.Match(line);
                    long place;
                    if (m.Success && long.TryParse(m.Groups[1].Value, out place))
                    {
                        close(t, false);
                        cur = new Session { Start = t, Place = place };
                    }
                }
                else if (cur != null)
                {
                    if (cur.Universe == 0 && line.Contains("GameJoinLoadTime"))
                    {
                        var m = Uni.Match(line);
                        long u;
                        if (m.Success && long.TryParse(m.Groups[1].Value, out u)) cur.Universe = u;
                    }
                    if (line.Contains("leaveUGCGameInternal")) close(t, false);
                    // Right after a teleport this line belongs to the previous server, so ignore it for 10 seconds.
                    else if (line.Contains("Client:Disconnect") && t - cur.Start > TimeSpan.FromSeconds(10)) close(t, true);
                }
            }
            if (cur != null)
            {
                if (stillOpen && now > cur.Start) { cur.End = now; cur.Live = true; found.Add(cur); }
                else close(last, false);
            }
            return found;
        }
    }

    public class Store
    {
        readonly string dir;
        readonly object gate = new object();
        readonly Dictionary<string, Session> sessions = new Dictionary<string, Session>();
        readonly Dictionary<long, Game> games = new Dictionary<long, Game>();
        readonly Dictionary<string, string> settings = new Dictionary<string, string>();
        readonly Dictionary<string, long> seen = new Dictionary<string, long>();
        readonly Dictionary<long, long> placeToUniverse = new Dictionary<long, long>();
        DateTime nextLookup = DateTime.MinValue;

        public static string DefaultDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RobloxHours"); }
        }
        static string LogDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "logs"); }
        }

        public Store(string folder)
        {
            dir = folder;
            Directory.CreateDirectory(dir);
            foreach (var p in Rows("settings.tsv", 2)) settings[p[0]] = p[1];
            foreach (var p in Rows("sessions.tsv", 4))
            {
                long a, b, place, uni;
                if (!long.TryParse(p[0], out a) || !long.TryParse(p[1], out b) || !long.TryParse(p[2], out place) || !long.TryParse(p[3], out uni)) continue;
                if (a <= 0 || b < a || b > DateTime.MaxValue.Ticks) continue;
                var s = new Session { Start = new DateTime(a, DateTimeKind.Utc), End = new DateTime(b, DateTimeKind.Utc), Place = place, Universe = uni };
                sessions[s.Key] = s;
            }
            foreach (var p in Rows("games.tsv", 5))
            {
                long id, f;
                if (long.TryParse(p[0], out id) && long.TryParse(p[4], out f) && f >= 0 && f < DateTime.MaxValue.Ticks)
                    games[id] = new Game { Id = id, Name = p[1], Creator = p[2], Icon = p[3], Fetched = new DateTime(f, DateTimeKind.Utc) };
            }
        }

        IEnumerable<string[]> Rows(string file, int cols)
        {
            string path = Path.Combine(dir, file);
            if (!File.Exists(path)) return new string[0][];
            return File.ReadAllLines(path, Encoding.UTF8).Select(l => l.Split('\t')).Where(p => p.Length == cols).ToList();
        }

        void Save(string file, IEnumerable<string> lines)
        {
            string path = Path.Combine(dir, file), tmp = path + ".tmp";
            File.WriteAllLines(tmp, lines, Encoding.UTF8);
            if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
        }

        static string Clean(object o) { return Regex.Replace(Convert.ToString(o) ?? "", @"[\t\r\n]+", " ").Trim(); }

        public string Get(string key, string fallback)
        {
            lock (gate) { string v; return settings.TryGetValue(key, out v) ? v : fallback; }
        }
        public void Set(string key, string value)
        {
            lock (gate)
            {
                settings[key] = Clean(value);
                Save("settings.tsv", settings.Select(p => p.Key + "\t" + p.Value));
            }
        }

        // Hours played before this app was installed: the player's own estimate, never measured.
        public double Before
        {
            get
            {
                double h;
                return double.TryParse(Get("before", "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out h) && h > 0 && h <= MaxBefore ? h : 0;
            }
            set { Set("before", Math.Max(0, Math.Min(MaxBefore, value)).ToString("0.##", CultureInfo.InvariantCulture)); }
        }
        public const double MaxBefore = 200000;   // more than every hour since Roblox opened in 2006

        public List<Session> Sessions() { lock (gate) return sessions.Values.OrderBy(s => s.Start).ToList(); }
        public Game GameFor(long id)
        {
            lock (gate) { Game g; return games.TryGetValue(id, out g) && g.Name != "" ? g : new Game { Id = id, Name = "Game " + id }; }
        }

        // Returns true when something changed.
        public bool Scan()
        {
            if (!Directory.Exists(LogDir)) return false;
            bool changed = false;
            var now = DateTime.UtcNow;
            var ignore = new DateTime(long.Parse(Get("ignoreBefore", "0")), DateTimeKind.Utc);
            var live = new HashSet<string>();

            foreach (var file in new DirectoryInfo(LogDir).GetFiles("*_Player_*.log"))
            {
                if (file.Name.Contains("CrashHandler")) continue;
                try
                {
                    bool open = IsOpen(file.FullName);
                    long stamp = file.Length, old;
                    if (!open && seen.TryGetValue(file.Name, out old) && old == stamp) continue;
                    List<Session> list;
                    using (var fs = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(fs, Encoding.UTF8))
                        list = LogReader.Parse(r, open, now);
                    if (open) seen.Remove(file.Name); else seen[file.Name] = stamp;

                    lock (gate)
                        foreach (var s in list)
                        {
                            if (s.End <= ignore) continue;
                            if (s.Live) live.Add(s.Key);
                            Session had;
                            if (sessions.TryGetValue(s.Key, out had))
                            {
                                if (s.Universe == 0) s.Universe = had.Universe;
                                if (had.End == s.End && had.Universe == s.Universe && had.Live == s.Live) continue;
                            }
                            sessions[s.Key] = s;
                            changed = true;
                        }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            lock (gate)
            {
                foreach (var s in sessions.Values.Where(x => x.Live && !live.Contains(x.Key))) { s.Live = false; changed = true; }
                if (changed) SaveSessions();
            }
            return changed;
        }

        void SaveSessions()
        {
            Save("sessions.tsv", sessions.Values.OrderBy(s => s.Start).Select(s => s.Start.Ticks + "\t" + s.End.Ticks + "\t" + s.Place + "\t" + s.Universe));
        }

        // Roblox keeps the log it is writing to open, so a sharing conflict means the client is running.
        static bool IsOpen(string path)
        {
            try { using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) return false; }
            catch (IOException) { return true; }
        }

        // Looks up names and icons from Roblox's public web API. Only game ids are sent.
        public bool LookupGames()
        {
            if (DateTime.UtcNow < nextLookup) return false;
            bool changed = false;
            try
            {
                List<Session> unknown;
                lock (gate) unknown = sessions.Values.Where(s => s.Universe == 0).ToList();
                foreach (var place in unknown.Select(s => s.Place).Distinct())
                {
                    long u;
                    if (!placeToUniverse.TryGetValue(place, out u))
                    {
                        var d = Json("https://apis.roblox.com/universes/v1/places/" + place + "/universe");
                        u = d["universeId"] == null ? 0 : Convert.ToInt64(d["universeId"]);
                        placeToUniverse[place] = u;
                    }
                    if (u == 0) continue;
                    lock (gate) { foreach (var s in unknown.Where(x => x.Place == place)) s.Universe = u; SaveSessions(); }
                    changed = true;
                }

                List<long> need;
                lock (gate)
                    need = sessions.Values.Select(s => s.Universe).Where(u => u != 0).Distinct()
                        .Where(u => !games.ContainsKey(u) || DateTime.UtcNow - games[u].Fetched > TimeSpan.FromDays(7)).Take(50).ToList();
                if (need.Count == 0) return changed;

                string ids = string.Join(",", need);
                var info = Items(Json("https://games.roblox.com/v1/games?universeIds=" + ids));
                var icons = Items(Json("https://thumbnails.roblox.com/v1/games/icons?universeIds=" + ids + "&size=150x150&format=Png&isCircular=false"));
                lock (gate)
                {
                    foreach (var id in need)
                    {
                        Game g;
                        if (!games.TryGetValue(id, out g)) games[id] = g = new Game { Id = id };
                        g.Fetched = DateTime.UtcNow;
                    }
                    foreach (var d in info)
                    {
                        Game g;
                        if (!games.TryGetValue(Convert.ToInt64(d["id"]), out g)) continue;
                        g.Name = Clean(d["name"]);
                        var c = d.ContainsKey("creator") ? d["creator"] as Dictionary<string, object> : null;
                        if (c != null) g.Creator = Clean(c["name"]);
                    }
                    foreach (var d in icons)
                    {
                        Game g;
                        Uri uri;
                        string url = d.ContainsKey("imageUrl") ? Clean(d["imageUrl"]) : "";
                        if (games.TryGetValue(Convert.ToInt64(d["targetId"]), out g) && Uri.TryCreate(url, UriKind.Absolute, out uri)
                            && uri.Scheme == "https" && uri.Host.EndsWith(".rbxcdn.com")) g.Icon = url;
                    }
                    Save("games.tsv", games.Values.Select(g => g.Id + "\t" + g.Name + "\t" + g.Creator + "\t" + g.Icon + "\t" + g.Fetched.Ticks));
                }
                return true;
            }
            catch (Exception)
            {
                nextLookup = DateTime.UtcNow.AddMinutes(2);   // offline or rate limited: try again later
                return changed;
            }
        }

        static Dictionary<string, object> Json(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = 10000;
            req.ReadWriteTimeout = 10000;
            req.UserAgent = "RobloxHours/1.0";
            using (var res = req.GetResponse())
            using (var r = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
                return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(r.ReadToEnd());
        }
        static List<Dictionary<string, object>> Items(Dictionary<string, object> d)
        {
            return ((System.Collections.IEnumerable)d["data"]).OfType<Dictionary<string, object>>().ToList();
        }

        public void ClearHistory()
        {
            lock (gate)
            {
                Set("ignoreBefore", DateTime.UtcNow.Ticks.ToString());
                Set("before", "0");
                sessions.Clear();
                seen.Clear();
                SaveSessions();
            }
        }

        public void ExportCsv(string path)
        {
            var lines = new List<string> { "Game,Started,Ended,Minutes" };
            foreach (var s in Sessions())
            {
                string name = GameFor(s.Universe).Name;
                if (name.Length > 0 && "=+-@".IndexOf(name[0]) >= 0) name = "'" + name;   // stop spreadsheets running it as a formula
                lines.Add("\"" + name.Replace("\"", "\"\"") + "\"," + s.Start.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "," +
                    s.End.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "," +
                    (s.End - s.Start).TotalMinutes.ToString("0.0", CultureInfo.InvariantCulture));
            }
            File.WriteAllLines(path, lines, new UTF8Encoding(true));
        }

        public void LoadDemo()
        {
            string[] names = { "Skyline Obby", "Pizza Shop Tycoon", "Dragon Valley", "Kart Dash", "Hide in the Attic", "Island Builders" };
            double[] weight = { 1.5, 0.9, 0.7, 0.45, 0.3, 0.2 };
            var rnd = new Random(7);
            for (int i = 0; i < names.Length; i++) games[i + 1] = new Game { Id = i + 1, Name = names[i], Creator = "Sample game" };
            for (int d = 0; d < 400; d++)
            {
                var t = DateTime.Today.AddDays(-d).AddHours(10);
                if (d == 0 && DateTime.Now < t.AddHours(5)) continue;
                for (int i = 0; i < names.Length; i++)
                {
                    if (rnd.NextDouble() < 0.4) continue;
                    var end = t.AddHours(weight[i] * (0.4 + rnd.NextDouble()));
                    var s = new Session { Start = t.ToUniversalTime(), End = end.ToUniversalTime(), Place = i + 1, Universe = i + 1 };
                    sessions[s.Key] = s;
                    t = end.AddMinutes(8);
                }
            }
        }
    }

    public class Row { public Game Game; public TimeSpan Time; public int Visits; }
    public class Bucket { public string Label, Full; public TimeSpan Time; }

    public class Stats
    {
        public TimeSpan Total, Longest, PerDay;
        public TimeSpan? Previous;
        public int Visits, Streak;
        public List<Row> Games = new List<Row>();
        public List<Bucket> Buckets = new List<Bucket>();
        public DateTime? First;

        static List<Span> Merge(IEnumerable<Span> spans, TimeSpan join)
        {
            var o = new List<Span>();
            foreach (var s in spans.OrderBy(x => x.A))
            {
                if (o.Count > 0 && s.A - o[o.Count - 1].B <= join)
                {
                    if (s.B > o[o.Count - 1].B) o[o.Count - 1] = new Span(o[o.Count - 1].A, s.B);
                }
                else o.Add(s);
            }
            return o;
        }
        static IEnumerable<Span> Clip(IEnumerable<Span> spans, DateTime a, DateTime b)
        {
            return spans.Where(s => s.B > a && s.A < b).Select(s => new Span(s.A > a ? s.A : a, s.B < b ? s.B : b));
        }
        static TimeSpan Sum(IEnumerable<Span> spans) { return TimeSpan.FromTicks(spans.Sum(s => (s.B - s.A).Ticks)); }

        public static TimeSpan On(List<Session> all, DateTime localDay)
        {
            var m = Merge(all.Select(s => new Span(s.Start, s.End)), TimeSpan.Zero);
            return Sum(Clip(m, localDay.ToUniversalTime(), localDay.AddDays(1).ToUniversalTime()));
        }

        public static Stats For(Store store, string period, DateTime nowLocal)
        {
            var all = store.Sessions();
            var st = new Stats();
            var today = nowLocal.Date;
            DateTime from, prev;
            bool byYear = false, byMonth = period == "year";
            if (period == "all")
            {
                var first = all.Count > 0 ? all[0].Start.ToLocalTime().Date : today;
                byYear = first < new DateTime(today.Year, today.Month, 1).AddMonths(-11);   // over 12 months: one bar per year
                byMonth = !byYear;
                from = prev = new DateTime(first.Year, byYear ? 1 : first.Month, 1);
            }
            else if (period == "year") { from = new DateTime(today.Year, today.Month, 1).AddMonths(-11); prev = from.AddMonths(-12); }
            else { int n = period == "month" ? 30 : 7; from = today.AddDays(1 - n); prev = from.AddDays(-n); }
            DateTime a = from.ToUniversalTime(), b = today.AddDays(1).ToUniversalTime();

            // Two Roblox windows open at once count once in the total.
            var line = Merge(all.Select(s => new Span(s.Start, s.End)), TimeSpan.Zero);
            st.Total = Sum(Clip(line, a, b));
            if (all.Count > 0)
            {
                st.First = all[0].Start.ToLocalTime();
                if (period != "all" && all[0].Start <= prev.AddDays(1).ToUniversalTime()) st.Previous = Sum(Clip(line, prev.ToUniversalTime(), a));
                var since = st.First.Value.Date > from ? st.First.Value.Date : from;
                st.PerDay = TimeSpan.FromTicks(st.Total.Ticks / Math.Max(1, (today - since).Days + 1));
            }

            var twoMin = TimeSpan.FromMinutes(2);
            foreach (var g in all.GroupBy(s => s.Universe != 0 ? s.Universe : -s.Place))
            {
                var spans = g.Select(s => new Span(s.Start, s.End)).ToList();
                var time = Sum(Clip(Merge(spans, TimeSpan.Zero), a, b));
                if (time <= TimeSpan.Zero) continue;
                var visits = Clip(Merge(spans, twoMin), a, b).ToList();   // switching servers is still one visit
                st.Games.Add(new Row { Game = g.Key > 0 ? store.GameFor(g.Key) : new Game { Name = "Game " + -g.Key }, Time = time, Visits = visits.Count });
                st.Visits += visits.Count;
                var top = visits.Max(v => v.B - v.A);
                if (top > st.Longest) st.Longest = top;
            }
            st.Games = st.Games.OrderByDescending(r => r.Time).ToList();

            for (var d = from; d <= today; d = byYear ? d.AddYears(1) : byMonth ? d.AddMonths(1) : d.AddDays(1))
            {
                var e = byYear ? d.AddYears(1) : byMonth ? d.AddMonths(1) : d.AddDays(1);
                st.Buckets.Add(new Bucket
                {
                    Label = d.ToString(byYear ? "yyyy" : byMonth ? "MMM" : period == "month" ? "MMM d" : "ddd"),
                    Full = d.ToString(byYear ? "yyyy" : byMonth ? "MMMM yyyy" : "dddd, MMM d"),
                    Time = Sum(Clip(line, d.ToUniversalTime(), e.ToUniversalTime()))
                });
            }

            var played = new HashSet<DateTime>();
            foreach (var s in line)
                for (var d = s.A.ToLocalTime().Date; d <= s.B.ToLocalTime().Date; d = d.AddDays(1)) played.Add(d);
            for (var d = played.Contains(today) ? today : today.AddDays(-1); played.Contains(d); d = d.AddDays(-1)) st.Streak++;
            return st;
        }
    }
}
