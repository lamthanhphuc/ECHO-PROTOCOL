using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace EchoProtocol.Telemetry
{
    public sealed class TelemetryTransportResult
    {
        public TelemetryTransportResult(
            bool hasTrustworthyResponse,
            IReadOnlyList<TelemetryAckItem> acknowledgements,
            string error = null)
        {
            HasTrustworthyResponse = hasTrustworthyResponse;
            Acknowledgements = acknowledgements ?? Array.Empty<TelemetryAckItem>();
            Error = error ?? string.Empty;
        }

        public bool HasTrustworthyResponse { get; }
        public IReadOnlyList<TelemetryAckItem> Acknowledgements { get; }
        public string Error { get; }
    }

    public interface ITelemetryTransport
    {
        void SendBatch(string batchJson, Action<TelemetryTransportResult> callback);
    }

    public sealed class TelemetryBatchSender
    {
        private readonly TelemetryBuffer _buffer;
        private readonly ITelemetryTransport _transport;
        private readonly ITelemetryLocalLog _localLog;
        private readonly int _batchSize;
        private readonly TelemetryBoundaryOutbox _boundaryOutbox;
        private DateTime _nextBoundaryReplayAt;
        private bool _inFlight;

        public TelemetryBatchSender(
            TelemetryBuffer buffer,
            ITelemetryTransport transport,
            int batchSize,
            ITelemetryLocalLog localLog = null,
            TelemetryBoundaryOutbox boundaryOutbox = null)
        {
            _buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            if (batchSize < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(batchSize));
            }

            _batchSize = batchSize;
            _localLog = localLog ?? new NullTelemetryLocalLog();
            _boundaryOutbox = boundaryOutbox;
        }

        public bool IsInFlight => _inFlight;
        public int FlushAttemptCount { get; private set; }
        public int TrustworthyResponseCount { get; private set; }
        public int TransportFailureCount { get; private set; }

        public bool TryFlush(DateTime nowUtc)
        {
            if (_inFlight)
            {
                return false;
            }

            var folder = _boundaryOutbox?.CurrentFolder();
            var batch = _buffer.GetReadyBatch(_batchSize, nowUtc);
            if (batch.Count == 0)
            {
                return TryReplayBoundaries(folder, nowUtc);
            }

            var immutableBatch = new List<TelemetryBufferedEvent>(batch);
            var json = TelemetryWireSerializer.SerializeBatch(immutableBatch);
            _inFlight = true;
            FlushAttemptCount++;
            _localLog.Append(
                "BATCH_ATTEMPT",
                null,
                new TelemetryJsonObject().AddInteger("eventCount", immutableBatch.Count).ToJson());

            _transport.SendBatch(json, result =>
            {
                _inFlight = false;
                var completedAt = DateTime.UtcNow;
                if (result != null && result.HasTrustworthyResponse)
                {
                    TrustworthyResponseCount++;
                    _buffer.ApplyAcknowledgements(
                        immutableBatch,
                        result.Acknowledgements,
                        completedAt);
                    AcknowledgeBoundaries(folder, result.Acknowledgements,
                        immutableBatch.Select(item => item.Event.Id));
                    _localLog.Append(
                        "BATCH_ACKNOWLEDGED",
                        null,
                        new TelemetryJsonObject()
                            .AddInteger("submitted", immutableBatch.Count)
                            .AddInteger("acknowledged", result.Acknowledgements.Count)
                            .ToJson());
                }
                else
                {
                    TransportFailureCount++;
                    var error = result?.Error ?? "NO_RESPONSE";
                    _buffer.ApplyTransportFailure(immutableBatch, completedAt, error);
                    _localLog.Append(
                        "BATCH_TRANSPORT_FAILURE",
                        null,
                        new TelemetryJsonObject().AddString("error", error).ToJson());
                }
            });

            return true;
        }

        private bool TryReplayBoundaries(string folder, DateTime nowUtc)
        {
            if (folder == null || nowUtc < _nextBoundaryReplayAt) return false;
            _nextBoundaryReplayAt = nowUtc.AddSeconds(15);
            IReadOnlyList<(Guid Id, string Wire)> batch;
            try { batch = _boundaryOutbox.ReadReady(folder, nowUtc, _batchSize, _buffer.ContainsPending); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            if (batch.Count == 0) return false;

            var wire = "{\"events\":[" + string.Join(",", batch.Select(item => item.Wire)) + "]}";
            _inFlight = true;
            _transport.SendBatch(wire, result =>
            {
                _inFlight = false;
                if (result?.HasTrustworthyResponse == true)
                    AcknowledgeBoundaries(folder, result.Acknowledgements, batch.Select(item => item.Id));
            });
            return true;
        }

        private void AcknowledgeBoundaries(string folder, IReadOnlyList<TelemetryAckItem> acknowledgements,
            IEnumerable<Guid> sent)
        {
            if (folder == null) return;
            try { _boundaryOutbox.Acknowledge(folder, acknowledgements, sent); }
            catch (IOException) { /* The saved envelope can be replayed with its original ID. */ }
            catch (UnauthorizedAccessException) { /* Keep the original for a later ack or recovery. */ }
        }
    }
}
