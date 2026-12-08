using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace EchoProtocol.Telemetry
{
    public sealed class TelemetryFileLocalLog : ITelemetryLocalLog
    {
        private readonly string _filePath;
        private readonly object _sync = new object();

        public TelemetryFileLocalLog(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("Telemetry log path is required.", nameof(filePath));
            }

            _filePath = filePath;
        }

        public string FilePath => _filePath;

        public void Append(string category, Guid? eventId, string detailsJson)
        {
            TelemetryJsonObject.ValidateObject(detailsJson, nameof(detailsJson));
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var line = new StringBuilder()
                .Append("{\"loggedAt\":\"")
                .Append(DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture))
                .Append("\",\"category\":\"")
                .Append(TelemetryJsonObject.Escape(category ?? string.Empty))
                .Append("\",\"eventId\":");

            if (eventId.HasValue)
            {
                line.Append('"').Append(eventId.Value.ToString("D")).Append('"');
            }
            else
            {
                line.Append("null");
            }

            line.Append(",\"details\":").Append(detailsJson).Append('}').AppendLine();
            lock (_sync)
            {
                File.AppendAllText(_filePath, line.ToString(), Encoding.UTF8);
            }
        }
    }

    public sealed class TelemetryBoundaryOutbox
    {
        private readonly string _root;
        private readonly Func<string> _accountAndEndpoint;

        public TelemetryBoundaryOutbox(string root, Func<string> accountAndEndpoint)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            _accountAndEndpoint = accountAndEndpoint ?? throw new ArgumentNullException(nameof(accountAndEndpoint));
        }

        public string CurrentFolder()
        {
            var scope = _accountAndEndpoint();
            if (string.IsNullOrWhiteSpace(scope)) return null;
            using var sha = SHA256.Create();
            var id = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(scope))).Replace("-", "");
            return Path.Combine(_root, id);
        }

        public bool TrySave(TelemetryEvent item, string wire)
        {
            var folder = CurrentFolder();
            if (folder == null) return false;
            var path = Path.Combine(folder, $"{item.TimestampUtc.Ticks:D19}-{item.Id:N}.pending");
            try
            {
                Directory.CreateDirectory(folder);
                if (File.Exists(path)) return true;
                var temp = path + ".tmp";
                using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var bytes = Encoding.UTF8.GetBytes(wire);
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(flushToDisk: true);
                }
                File.Move(temp, path);
                return true;
            }
            catch (IOException) { return File.Exists(path); }
            catch (UnauthorizedAccessException) { return false; }
        }

        public IReadOnlyList<(Guid Id, string Wire)> ReadReady(
            string folder, DateTime utcNow, int limit, Func<Guid, bool> inMemory)
        {
            var entries = new List<(Guid, string)>();
            if (!Directory.Exists(folder)) return entries;
            foreach (var path in Directory.EnumerateFiles(folder, "*.pending").OrderBy(value => value, StringComparer.Ordinal))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (name.Length != 52 || !long.TryParse(name.Substring(0, 19), NumberStyles.None,
                        CultureInfo.InvariantCulture, out var ticks) ||
                    !Guid.TryParseExact(name.Substring(20), "N", out var id)) continue;
                if (inMemory(id)) continue;
                if (ticks < utcNow.AddDays(-1).Ticks)
                {
                    Close(path, ".expired");
                    continue;
                }
                entries.Add((id, File.ReadAllText(path, Encoding.UTF8)));
                if (entries.Count == limit) break;
            }
            return entries;
        }

        public void Acknowledge(string folder, IReadOnlyList<TelemetryAckItem> acknowledgements,
            IEnumerable<Guid> submitted)
        {
            if (!Directory.Exists(folder)) return;
            var ids = new HashSet<Guid>(submitted);
            foreach (var ack in acknowledgements)
            {
                if (!ids.Contains(ack.Id)) continue;
                var confirmed = ack.Status == TelemetryAckStatus.Accepted ||
                    ack.Status == TelemetryAckStatus.DuplicateAlreadyAccepted;
                // Authority can become available again when the result is recovered.
                if (!confirmed && (ack.Status != TelemetryAckStatus.PermanentlyRejected ||
                        ack.RejectReason == "TELEMETRY_USER_MISMATCH")) continue;
                foreach (var path in Directory.EnumerateFiles(folder, $"*-{ack.Id:N}.pending"))
                    Close(path, confirmed ? null : ".rejected");
            }
        }

        private static void Close(string path, string ending)
        {
            if (ending == null) File.Delete(path);
            else File.Move(path, Path.ChangeExtension(path, ending));
        }
    }
}
