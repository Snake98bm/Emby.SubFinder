using System;
using System.IO;
using System.Text;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;

namespace Emby.SubFinder
{
    /// <summary>
    /// Reads and writes the settings in "SubFinder.json" in Emby's plugin settings folder. The task shares one cached
    /// copy; the settings page always edits its own copy.
    /// </summary>
    public class OptionsStore
    {
        private readonly IJsonSerializer _json;
        private readonly ILogger _log;
        private readonly object _lock = new object();
        private PluginOptions _options;

        public OptionsStore(string configurationsFolder, string pluginName, IJsonSerializer json, ILogger log)
        {
            FilePath = Path.Combine(configurationsFolder, pluginName + ".json");
            _json = json;
            _log = log;
        }

        public string FilePath { get; }

        public PluginOptions Get()
        {
            lock (_lock)
            {
                if (_options != null) return _options;
                _options = new PluginOptions();
                try
                {
                    if (File.Exists(FilePath))
                    {
                        using (var stream = File.OpenRead(FilePath))
                        {
                            _options = (PluginOptions)new PluginOptions().DeserializeFromJsonStream(stream, _json);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _log.ErrorException("SubFinder: could not read settings from {0}, using defaults", ex, FilePath);
                }
                return _options;
            }
        }

        public PluginOptions GetCopy()
        {
            lock (_lock)
            {
                return Clone(Get());
            }
        }

        public void Save(PluginOptions options)
        {
            lock (_lock)
            {
                var clean = Clone(options);
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                using (var stream = new FileStream(FilePath, FileMode.Create, FileAccess.Write))
                {
                    _json.SerializeToStream(clean, stream, new JsonSerializerOptions { Indent = true });
                }
                _options = clean;
            }
        }

        private PluginOptions Clone(PluginOptions options)
        {
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(_json.SerializeToString(options))))
            {
                return (PluginOptions)new PluginOptions().DeserializeFromJsonStream(stream, _json);
            }
        }
    }
}
