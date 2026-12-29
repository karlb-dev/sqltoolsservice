//
// Copyright (c) Microsoft. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.
//

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.SqlTools.Sts2.Runtime.Envelopes;

namespace Microsoft.SqlTools.Sts2.Runtime.Journaling
{
    /// <summary>The mandatory ordered first sink. Append failures stop the coordinator.</summary>
    public interface IWriteAheadJournal : IAsyncDisposable
    {
        long LatestSeq { get; }
        ValueTask AppendAsync(Sts2Envelope envelope, bool flush);
        ValueTask FlushAsync();
    }

    /// <summary>
    /// For hosts that prohibit local persistence. Keep only a bounded history of numeric
    /// causality, never payloads, names or digests. Each append is a publication barrier.
    /// No durable replay or export is available in this mode.
    /// </summary>
    public sealed class VolatileJournal : IWriteAheadJournal
    {
        private readonly (long Seq, long? Cause, int ConfigVersion)[] history = new (long, long?, int)[256];
        private long latest;
        private bool disposed;

        public long LatestSeq => Volatile.Read(ref latest);

        public ValueTask AppendAsync(Sts2Envelope envelope, bool flush)
        {
            ArgumentNullException.ThrowIfNull(envelope);
            lock (history)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (envelope.Seq != latest + 1)
                {
                    throw new InvalidOperationException("Journal sequence must be contiguous.");
                }
                history[(envelope.Seq - 1) % history.Length] = (envelope.Seq, envelope.Cause, envelope.ConfigVersion);
                Volatile.Write(ref latest, envelope.Seq);
            }
            return ValueTask.CompletedTask;
        }

        /// <summary>Read a stable, chronological copy of at most the last 256 causal edges.</summary>
        public (long Seq, long? Cause, int ConfigVersion)[] Snapshot()
        {
            lock (history)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                int count = (int)Math.Min(history.Length, latest);
                var result = new (long, long?, int)[count];
                for (int i = 0; i < count; i++)
                {
                    result[i] = history[(latest - count + i) % history.Length];
                }
                return result;
            }
        }

        public ValueTask FlushAsync() => ValueTask.CompletedTask;

        public ValueTask DisposeAsync()
        {
            lock (history)
            {
                disposed = true;
                Array.Clear(history);
            }
            return ValueTask.CompletedTask;
        }
    }
}
