using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using MediaBrowser.Model.Attributes;

namespace Emby.SubFinder
{
    public enum SettingsTabId
    {
        Run,
        Account,
        Matching,
        Order,
        Successes,
        Errors,
        Logs
    }

    /// <summary>
    /// What the settings page shows on each tab, in order: headings, settings and the page's own parts (the run status,
    /// the lists, the logs). Each setting's label, description, limits and when it shows come from its property in
    /// <see cref="PluginOptions"/>, so they're written once.
    /// </summary>
    internal static class SettingsLayout
    {
        internal const string Heading = "heading";
        internal const string Field = "field";
        internal const string Widget = "widget";

        // The page's own parts, drawn by settings.js.
        internal const string RunWidget = "run";
        internal const string AccountWidget = "account";
        internal const string QuotaWidget = "quota";
        internal const string SuccessesWidget = "successes";
        internal const string ErrorsWidget = "errors";
        internal const string LogsWidget = "logs";
        internal const string UpdateWidget = "update";

        internal sealed class TabLayout
        {
            public SettingsTabId Id;
            public string Name;
            public (string Kind, string Value)[] Entries;
        }

        private static (string, string) H(string text) => (Heading, text);
        private static (string, string) F(string property) => (Field, property);
        private static (string, string) W(string widget) => (Widget, widget);

        internal static readonly TabLayout[] Tabs =
        {
            new TabLayout
            {
                Id = SettingsTabId.Run, Name = "Run", Entries = new[]
                {
                    W(RunWidget),
                    F(nameof(PluginOptions.TestMode)),
                    F(nameof(PluginOptions.Libraries)),
                    F(nameof(PluginOptions.OnlyPathContains)),
                    F(nameof(PluginOptions.AutoStart)),
                    H("Updates"),
                    W(UpdateWidget),
                    F(nameof(PluginOptions.AutoUpdate)),
                    F(nameof(PluginOptions.RestartForUpdate)),
                    F(nameof(PluginOptions.UpdateToBeta)),
                    H("Advanced"),
                    F(nameof(PluginOptions.SearchesPerRun)),
                    F(nameof(PluginOptions.KeepLogDays)),
                    F(nameof(PluginOptions.ShowInSidebar))
                }
            },
            new TabLayout
            {
                Id = SettingsTabId.Account, Name = "Account", Entries = new[]
                {
                    H("SubFinder's own OpenSubtitles account"),
                    F(nameof(PluginOptions.UseOwnAccount)),
                    F(nameof(PluginOptions.OwnApiKey)),
                    F(nameof(PluginOptions.OwnUserName)),
                    F(nameof(PluginOptions.OwnPassword)),
                    F(nameof(PluginOptions.OwnDailyLimit)),
                    W(AccountWidget),
                    H("Emby's account"),
                    F(nameof(PluginOptions.UseEmbyAccount))
                }
            },
            new TabLayout
            {
                Id = SettingsTabId.Matching, Name = "Matching", Entries = new[]
                {
                    H("Which videos"),
                    F(nameof(PluginOptions.WantedLanguages)),
                    F(nameof(PluginOptions.UntaggedCounts)),
                    F(nameof(PluginOptions.PictureSubtitlesCount)),
                    H("Which subtitles"),
                    F(nameof(PluginOptions.HashOnly)),
                    F(nameof(PluginOptions.AllowHearingImpaired)),
                    F(nameof(PluginOptions.AllowMachineTranslated)),
                    F(nameof(PluginOptions.DownloadsPerVideo)),
                    H("Checks on each download"),
                    F(nameof(PluginOptions.CheckTiming)),
                    F(nameof(PluginOptions.TimingToleranceMs)),
                    F(nameof(PluginOptions.UnsureTiming)),
                    F(nameof(PluginOptions.RemoveAds))
                }
            },
            new TabLayout
            {
                Id = SettingsTabId.Order, Name = "Order and quota", Entries = new[]
                {
                    H("Processing order"),
                    F(nameof(PluginOptions.OrderGroup)),
                    F(nameof(PluginOptions.OrderWithin)),
                    F(nameof(PluginOptions.NextUpFirst)),
                    H("Daily quota"),
                    W(QuotaWidget),
                    F(nameof(PluginOptions.EmbyDailyLimit)),
                    F(nameof(PluginOptions.EmbyLeaveUnused)),
                    F(nameof(PluginOptions.MinutesBeforeReset)),
                    F(nameof(PluginOptions.FollowOwnReset))
                }
            },
            new TabLayout
            {
                Id = SettingsTabId.Successes, Name = "Successes", Entries = new[]
                {
                    W(SuccessesWidget)
                }
            },
            new TabLayout
            {
                Id = SettingsTabId.Errors, Name = "Errors", Entries = new[]
                {
                    F(nameof(PluginOptions.MaxFailedRuns)),
                    F(nameof(PluginOptions.RetryErrorsWhenDone)),
                    F(nameof(PluginOptions.RetryErrorDownloads)),
                    F(nameof(PluginOptions.RetryNothingDays)),
                    F(nameof(PluginOptions.RetryAfterUpdate)),
                    W(ErrorsWidget)
                }
            },
            new TabLayout
            {
                Id = SettingsTabId.Logs, Name = "Logs", Entries = new[]
                {
                    W(LogsWidget)
                }
            }
        };

        /// <summary>Every setting on the page, in page order.</summary>
        internal static IEnumerable<string> FieldNames =>
            Tabs.SelectMany(t => t.Entries).Where(e => e.Kind == Field).Select(e => e.Value);

        internal static PropertyInfo Property(string name) =>
            typeof(PluginOptions).GetProperty(name, BindingFlags.Public | BindingFlags.Instance);

        internal static bool IsSecret(PropertyInfo p) => p.GetCustomAttribute<SecretAttribute>() != null;

        /// <summary>How the page draws one setting.</summary>
        internal static FieldDto Describe(string name)
        {
            var p = Property(name) ?? throw new ArgumentException("No setting called " + name);
            var dto = new FieldDto
            {
                Name = name,
                Label = p.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName ?? name,
                Description = p.GetCustomAttribute<DescriptionAttribute>()?.Description ?? "",
                Min = p.GetCustomAttribute<MinValueAttribute>()?.MinValue,
                Max = p.GetCustomAttribute<MaxValueAttribute>()?.MaxValue
            };

            var source = p.GetCustomAttribute<SelectItemsSourceAttribute>()?.SourcePropertyName;
            if (p.PropertyType == typeof(bool)) dto.Kind = "bool";
            else if (p.PropertyType == typeof(int)) dto.Kind = "int";
            else if (p.PropertyType.IsEnum)
            {
                dto.Kind = "select";
                // A value's [Description] is its label; otherwise its name in words.
                dto.Options = Enum.GetNames(p.PropertyType).Select(v => new OptionDto
                {
                    Value = v,
                    Name = p.PropertyType.GetField(v)?.GetCustomAttribute<DescriptionAttribute>()?.Description ?? Words(v)
                }).ToList();
            }
            else if (source != null)
            {
                dto.Kind = p.GetCustomAttribute<EditMultilSelectAttribute>() != null ? "multiselect" : "select";
                dto.Source = source;
            }
            else if (IsSecret(p)) dto.Kind = "secret";
            else dto.Kind = "text";

            if (p.GetCustomAttribute<VisibleConditionAttribute>() is VisibleConditionAttribute visible)
            {
                dto.VisibleIf = new ConditionDto
                {
                    Field = visible.TargetProperty,
                    Is = visible.SimpleCondition?.ToString() ?? visible.ValueCondition?.ToString(),
                    Value = visible.Value?.ToString()
                };
            }
            return dto;
        }

        /// <summary>"NextToOriginal" → "Next to original".</summary>
        internal static string Words(string name)
        {
            var words = Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();
            return char.ToUpperInvariant(words[0]) + words.Substring(1);
        }

        /// <summary>Every setting's value as text, as the page edits it. A secret is never sent: its box starts empty.</summary>
        internal static Dictionary<string, string> Values(PluginOptions options) =>
            FieldNames.ToDictionary(n => n, n => IsSecret(Property(n)) ? "" : Format(Property(n).GetValue(options)));

        /// <summary>The secrets that have a saved value, so the page can say "saved" without showing it.</summary>
        internal static List<string> SavedSecrets(PluginOptions options) =>
            FieldNames.Where(n => IsSecret(Property(n)) && !string.IsNullOrEmpty(Property(n).GetValue(options) as string)).ToList();

        private static string Format(object value) =>
            value is bool b ? (b ? "true" : "false")
            : value is int i ? i.ToString(CultureInfo.InvariantCulture)
            : value?.ToString() ?? "";

        /// <summary>Puts the page's values into the settings. Names the page doesn't show are ignored.</summary>
        /// <returns>What's wrong with a value, or null.</returns>
        internal static string Apply(PluginOptions options, IDictionary<string, string> values)
        {
            if (values == null) return null;
            var shown = new HashSet<string>(FieldNames);
            foreach (var pair in values)
            {
                if (!shown.Contains(pair.Key)) continue;
                var p = Property(pair.Key);
                var label = p.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName ?? p.Name;
                var text = pair.Value ?? "";
                if (p.PropertyType == typeof(bool))
                {
                    if (!bool.TryParse(text, out var b)) return $"'{label}' must be on or off.";
                    p.SetValue(options, b);
                }
                else if (p.PropertyType == typeof(int))
                {
                    if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return $"'{label}' must be a whole number.";
                    var min = p.GetCustomAttribute<MinValueAttribute>()?.MinValue;
                    var max = p.GetCustomAttribute<MaxValueAttribute>()?.MaxValue;
                    if (n < min || n > max) return $"'{label}' must be between {min} and {max}.";
                    p.SetValue(options, n);
                }
                else if (p.PropertyType.IsEnum)
                {
                    if (!Enum.GetNames(p.PropertyType).Contains(text)) return $"'{label}' has no choice '{text}'.";
                    p.SetValue(options, Enum.Parse(p.PropertyType, text));
                }
                else if (IsSecret(p))
                {
                    // An empty box keeps what's saved; the page can't show it, so it can't send it back either.
                    if (text.Length > 0) p.SetValue(options, text);
                }
                else p.SetValue(options, text.Trim());
            }
            return null;
        }

        internal static List<TabDto> Page() => Tabs.Select(t => new TabDto
        {
            Id = t.Id.ToString(),
            Name = t.Name,
            Entries = t.Entries.Select(e => new EntryDto
            {
                Kind = e.Kind,
                Text = e.Kind == Field ? null : e.Value,
                Field = e.Kind == Field ? Describe(e.Value) : null
            }).ToList(),
            Help = SettingsHelp.For(t.Id).Select(h => new HelpDto { Setting = h.Setting, Text = h.Text }).ToList()
        }).ToList();
    }

    public class TabDto
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public List<EntryDto> Entries { get; set; }
        public List<HelpDto> Help { get; set; }
    }

    public class EntryDto
    {
        public string Kind { get; set; }
        public string Text { get; set; }
        public FieldDto Field { get; set; }
    }

    public class FieldDto
    {
        public string Name { get; set; }
        public string Label { get; set; }
        public string Description { get; set; }
        public string Kind { get; set; }
        public int? Min { get; set; }
        public int? Max { get; set; }
        public string Source { get; set; }
        public List<OptionDto> Options { get; set; }
        public ConditionDto VisibleIf { get; set; }
    }

    public class ConditionDto
    {
        public string Field { get; set; }
        public string Is { get; set; }
        public string Value { get; set; }
    }

    public class OptionDto
    {
        public string Value { get; set; }
        public string Name { get; set; }
    }

    public class HelpDto
    {
        public string Setting { get; set; }
        public string Text { get; set; }
    }
}
