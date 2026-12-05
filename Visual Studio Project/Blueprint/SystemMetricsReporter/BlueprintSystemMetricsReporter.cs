// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.SystemMetricsReporter
{
    /// <summary>Collects host and application measurements and passes each requested sample to a reporter implementation.</summary>
    public abstract class BlueprintSystemMetricsReporter : IDisposable
    {
        private readonly object fSyncRoot = new object();
        private readonly SystemMetricsReader fReader = new SystemMetricsReader();
        private readonly string fMachineName;
        private readonly TimeSpan fRetention;
        private bool fIsInitialized;
        private bool fIsDisposed;

        /// <summary>Configures retention and captures the name of the machine running the reporter.</summary>
        /// <param name="retention">The positive duration for which to retain samples.</param>
        /// <exception cref="ArgumentOutOfRangeException">The retention duration is zero or negative.</exception>
        protected BlueprintSystemMetricsReporter(TimeSpan retention)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retention, TimeSpan.Zero);
            fRetention = retention;
            fMachineName = Environment.MachineName;
        }

        /// <summary>Initializes the reporter implementation and captures the starting CPU measurement.</summary>
        /// <remarks>Call this after construction and before reporting. A successful initialization is reused by later calls.</remarks>
        /// <exception cref="ObjectDisposedException">The reporter has been disposed.</exception>
        /// <exception cref="Exception">Reporter initialization fails. The caller can retry initialization.</exception>
        public void Initialize()
        {
            lock (fSyncRoot)
            {
                ObjectDisposedException.ThrowIf(fIsDisposed, this);
                if (fIsInitialized)
                {
                    return;
                }

                InitializeReporter();
                fReader.ReadCpuUsage();
                fIsInitialized = true;
            }
        }

        /// <summary>Collects and writes one sample to the reporter's destination before returning.</summary>
        /// <remarks>The caller chooses when to report. Implementations use CollectSample to obtain the measurements.</remarks>
        public abstract void WriteReport();

        /// <summary>Deletes reports that are older than the configured retention duration.</summary>
        /// <remarks>The caller chooses when to delete expired reports. Implementations use GetRetentionCutoffUtc to determine the cutoff.</remarks>
        public abstract void DeleteExpiredReports();

        /// <summary>Collects the source information and measurements for one report.</summary>
        /// <returns>The collected sample, with zero for unavailable measurements.</returns>
        /// <exception cref="ObjectDisposedException">The reporter has been disposed.</exception>
        /// <exception cref="InvalidOperationException">The reporter has not been initialized.</exception>
        protected SystemMetricsSample CollectSample()
        {
            lock (fSyncRoot)
            {
                EnsureInitialized();
                DateTime sampledAtUtc = DateTime.UtcNow;
                double cpuUsagePercent = fReader.ReadCpuUsage() ?? 0;
                (long TotalBytes, long AvailableBytes) systemRam = SystemMetricsReader.ReadSystemRam() ?? (0, 0);
                long workingSetBytes = Math.Max(0, Environment.WorkingSet);
                return new SystemMetricsSample(sampledAtUtc, fMachineName, cpuUsagePercent,
                    systemRam.TotalBytes, systemRam.AvailableBytes, workingSetBytes);
            }
        }

        /// <summary>Calculates the UTC cutoff for expired reports using the current time and retention duration.</summary>
        /// <returns>The UTC timestamp before which reports are expired.</returns>
        /// <exception cref="ObjectDisposedException">The reporter has been disposed.</exception>
        /// <exception cref="InvalidOperationException">The reporter has not been initialized.</exception>
        protected DateTime GetRetentionCutoffUtc()
        {
            lock (fSyncRoot)
            {
                EnsureInitialized();
                long cutoffTicks = Math.Max(DateTime.MinValue.Ticks, DateTime.UtcNow.Ticks - fRetention.Ticks);
                return new DateTime(cutoffTicks, DateTimeKind.Utc);
            }
        }

        /// <summary>Prepares the destination for writing samples.</summary>
        /// <remarks>Runs synchronously inside Initialize and may be called again after a failed initialization.</remarks>
        protected abstract void InitializeReporter();

        /// <summary>Releases the resources used by the reporter.</summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>Releases resources owned by the reporter and its implementation.</summary>
        /// <param name="disposing">Whether to release managed resources during explicit disposal.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
            {
                lock (fSyncRoot)
                {
                    if (!fIsDisposed)
                    {
                        fIsDisposed = true;
                        fReader.Dispose();
                    }
                }
            }
        }

        /// <summary>Verifies that the reporter is available while its state is locked.</summary>
        /// <exception cref="ObjectDisposedException">The reporter has been disposed.</exception>
        /// <exception cref="InvalidOperationException">The reporter has not been initialized.</exception>
        private void EnsureInitialized()
        {
            ObjectDisposedException.ThrowIf(fIsDisposed, this);
            if (!fIsInitialized)
            {
                throw new InvalidOperationException("Call Initialize before using the system metrics reporter.");
            }
        }

        /// <summary>The duration for which to retain samples.</summary>
        public TimeSpan Retention
        {
            get
            {
                return fRetention;
            }
        }
    }
}
