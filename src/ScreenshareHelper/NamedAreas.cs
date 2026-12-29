using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;
using ScreenshareHelper.Properties;

namespace ScreenshareHelper
{
    /// <summary>
    /// Areas saved under a name, e.g. "PowerPoint". Like the areas in <see cref="AreaProfiles"/> they are absolute
    /// desktop coordinates, so each monitor layout has its own ones. All modes share them.
    /// </summary>
    internal static class NamedAreas
    {
        private sealed class Entry
        {
            public string Layout { get; set; }
            public string Name { get; set; }
            public string Area { get; set; }
            public List<Link> Apps { get; set; } = new List<Link>();
        }

        /// <summary>An app that is only shared through the area, and where its window has to be for that.</summary>
        private sealed class Link
        {
            public string App { get; set; }
            public string Window { get; set; }
        }

        /// <summary>The areas of the current monitor layout, sorted by name.</summary>
        public static List<(string name, Rectangle area, List<string> apps)> Current()
        {
            var result = new List<(string name, Rectangle area, List<string> apps)>();
            foreach (var entry in Load().Where(IsCurrentLayout).OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
                if (AreaProfiles.TryParse(entry.Area, out var area))
                    result.Add((entry.Name, area, entry.Apps?.Select(l => l.App).ToList() ?? new List<string>()));
            return result;
        }

        public static bool Exists(string name) => Load().Any(e => IsCurrentLayout(e) && SameName(e.Name, name));

        /// <summary>Saves an area, replacing one with the same name.</summary>
        public static void Save(string name, Rectangle area)
        {
            var entries = Load();
            var entry = entries.FirstOrDefault(e => IsCurrentLayout(e) && SameName(e.Name, name));
            if (entry == null)
                entries.Add(entry = new Entry { Layout = Settings.Default.AreaLayout });
            entry.Name = name;
            entry.Area = AreaProfiles.Format(area.Location, area.Size);
            Store(entries);
        }

        /// <summary>
        /// The area an app (process name) is linked to and the window bounds it is valid for; null if there is none.
        /// If it is only linked in another monitor layout, the bounds are empty: no window fits, so it isn't shared as a whole.
        /// </summary>
        public static (string name, Rectangle area, Rectangle window)? ForApp(string app)
        {
            if (app == null || string.IsNullOrEmpty(Settings.Default.NamedAreas))
                return null;
            bool linkedElsewhere = false;
            foreach (var entry in Load())
            {
                if (entry.Apps?.FirstOrDefault(l => SensitiveApps.Same(l.App, app)) is not Link link)
                    continue;
                if (IsCurrentLayout(entry) && AreaProfiles.TryParse(entry.Area, out var area) && AreaProfiles.TryParse(link.Window, out var window))
                    return (entry.Name, area, window);
                linkedElsewhere = true;
            }
            return linkedElsewhere ? (null, Rectangle.Empty, Rectangle.Empty) : null;
        }

        /// <summary>Links an app to an area of this monitor layout (and to no other one), or removes all its links if <paramref name="name"/> is null.</summary>
        public static void LinkApp(string app, string name, Rectangle window)
        {
            var entries = Load();
            foreach (var entry in entries.Where(e => name == null || IsCurrentLayout(e)))
            {
                entry.Apps ??= new List<Link>();
                entry.Apps.RemoveAll(l => SensitiveApps.Same(l.App, app));
                if (name != null && SameName(entry.Name, name))
                    entry.Apps.Add(new Link { App = app, Window = AreaProfiles.Format(window.Location, window.Size) });
            }
            Store(entries);
        }

        /// <summary>
        /// The monitor layout changed. A new layout takes over the areas that still lie on a monitor. A known one keeps its own,
        /// but an area that is now shared stays linked to its app: otherwise it would show the wrong part of it without a warning.
        /// </summary>
        public static void CarryOver(string previousLayout, bool newLayout, List<Rectangle> monitors, params Rectangle[] shared)
        {
            var entries = Load();
            var added = new List<Entry>();
            foreach (var entry in entries.Where(e => e.Layout == previousLayout))
            {
                if (!AreaProfiles.TryParse(entry.Area, out var area) || !monitors.Any(m => m.Contains(area))
                    || !newLayout && !(entry.Apps?.Count > 0 && shared.Contains(area))
                    || entries.Any(e => IsCurrentLayout(e) && e.Area == entry.Area))
                    continue;
                var name = entry.Name;
                while (entries.Concat(added).Any(e => IsCurrentLayout(e) && SameName(e.Name, name)))
                    name += " 2";
                added.Add(new Entry { Layout = Settings.Default.AreaLayout, Name = name, Area = entry.Area,
                    Apps = entry.Apps?.Select(l => new Link { App = l.App, Window = l.Window }).ToList() ?? new List<Link>() });
            }
            if (added.Count > 0)
                Store(entries.Concat(added).ToList());
        }

        /// <summary>Renames an area, replacing one that already has the new name.</summary>
        public static void Rename(string name, string newName)
        {
            var entries = Load();
            var renamed = entries.FirstOrDefault(e => IsCurrentLayout(e) && SameName(e.Name, name));
            if (renamed == null)
                return;
            entries.RemoveAll(e => e != renamed && IsCurrentLayout(e) && SameName(e.Name, newName));
            renamed.Name = newName;
            Store(entries);
        }

        public static void Delete(string name)
        {
            var entries = Load();
            entries.RemoveAll(e => IsCurrentLayout(e) && SameName(e.Name, name));
            Store(entries);
        }

        private static bool IsCurrentLayout(Entry entry) => entry.Layout == Settings.Default.AreaLayout;

        private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase);

        private static List<Entry> Load()
        {
            try
            {
                if (!string.IsNullOrEmpty(Settings.Default.NamedAreas))
                    return JsonSerializer.Deserialize<List<Entry>>(Settings.Default.NamedAreas) ?? new List<Entry>();
            }
            catch (JsonException ex)
            {
                Debug.WriteLine(ex);
            }
            return new List<Entry>();
        }

        private static void Store(List<Entry> entries)
        {
            Settings.Default.NamedAreas = JsonSerializer.Serialize(entries);
            Settings.Default.Save();
        }

        /// <summary>Asks for the name of an area; null if cancelled. Asks before an existing one is replaced.</summary>
        public static string AskForName(string title, string name = "") => AskForName(title, name, null, out _);

        /// <param name="app">If not null, the user can choose to link the area to this app.</param>
        public static string AskForName(string title, string name, string app, out bool linkApp)
        {
            using var form = new Form
            {
                Text = title,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterScreen,
                AutoScaleMode = AutoScaleMode.Font,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimizeBox = false,
                MaximizeBox = false,
                TopMost = true,
                Padding = new Padding(12),
            };
            var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
            var text = new TextBox { Text = name, Width = 280, MaxLength = 50 };
            var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right };
            var ok = new Button { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK, Enabled = name.Trim() != "" };
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            text.TextChanged += (s, e) => ok.Enabled = text.Text.Trim() != "";
            var link = new CheckBox { Text = $"Only for {app}: freeze the picture while its window is not in this place", AutoSize = true };
            buttons.Controls.AddRange(new Control[] { ok, cancel });
            layout.Controls.AddRange(new Control[] { new Label { Text = "Name, e.g. PowerPoint:", AutoSize = true }, text });
            if (app != null)
                layout.Controls.Add(link);
            layout.Controls.Add(buttons);
            form.Controls.Add(layout);
            form.AcceptButton = ok;
            form.CancelButton = cancel;

            while (form.ShowDialog() == DialogResult.OK)
            {
                var newName = text.Text.Trim();
                if (SameName(newName, name) || !Exists(newName) || MessageBox.Show($"Replace the area \"{newName}\"?", "ScreenshareHelper",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    linkApp = link.Checked;
                    return newName;
                }
            }
            linkApp = false;
            return null;
        }
    }
}
