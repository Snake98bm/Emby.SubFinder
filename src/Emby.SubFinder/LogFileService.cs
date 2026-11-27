using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace Emby.SubFinder
{
    /// <summary>A SubFinder log, for the "open in a new window" and "download" links on the settings page.</summary>
    [Route(Path, "GET", IsHidden = true)]
    [Unauthenticated] // a new browser window has no Emby login; the secret key in the link guards it instead
    public class GetSubFinderLog
    {
        public const string Path = "/SubFinder/Log";

        public string Name { get; set; }
        public string Key { get; set; }
        public bool Download { get; set; }

        /// <summary>The link to a log, as shown on the settings page.</summary>
        public static string Link(string name, string key, bool download) =>
            "/emby" + Path + "?Name=" + Uri.EscapeDataString(name) + "&Key=" + key + (download ? "&Download=true" : "");
    }

    public class LogFileService : IService, IRequiresRequest
    {
        private readonly IHttpResultFactory _results;
        private readonly string _logDirectory;

        public LogFileService(IHttpResultFactory results, IApplicationPaths appPaths)
        {
            _results = results;
            _logDirectory = appPaths.LogDirectoryPath;
        }

        public IRequest Request { get; set; }

        public object Get(GetSubFinderLog request)
        {
            if (Plugin.Instance == null || !Plugin.Instance.LogLinkKey.IsValid(request.Key, DateTime.UtcNow))
                throw new SecurityException("This link has expired. Open SubFinder's settings page again for a new one.");

            // Only SubFinder's own logs, by exact name: no paths, no other files.
            var eventLog = Core.EventLog.IsEventLog(request.Name);
            if (string.IsNullOrEmpty(request.Name) || (!eventLog && !RunLog.ListFiles(_logDirectory).Contains(request.Name)))
                throw new FileNotFoundException("No SubFinder log with that name.");

            var headers = new Dictionary<string, string>();
            if (request.Download) headers["Content-Disposition"] = "attachment; filename=\"" + request.Name + "\"";

            var text = eventLog ? new Core.EventLog(_logDirectory, request.Name).ReadAll() : RunLog.ReadAll(_logDirectory, request.Name);
            return _results.GetResult(Request, new MemoryStream(Encoding.UTF8.GetBytes(text)), "text/plain; charset=utf-8", headers);
        }
    }
}
