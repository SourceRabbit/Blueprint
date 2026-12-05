// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.SystemMetricsReporter
{
    /// <summary>Contains the source and measurements of a system metrics report.</summary>
    public sealed class SystemMetricsSample
    {
        private readonly DateTime fSampledAtUtc;
        private readonly string fMachineName;
        private readonly double fCpuUsagePercent;
        private readonly long fSystemTotalRamBytes;
        private readonly long fSystemAvailableRamBytes;
        private readonly long fApplicationWorkingSetBytes;

        /// <summary>Captures the measurements and their source.</summary>
        /// <param name="sampledAtUtc">The UTC time at which sampling began.</param>
        /// <param name="machineName">The machine running the application.</param>
        /// <param name="cpuUsagePercent">Host CPU usage as a percentage, or zero when unavailable.</param>
        /// <param name="systemTotalRamBytes">Total physical RAM in bytes, or zero when unavailable.</param>
        /// <param name="systemAvailableRamBytes">Available physical RAM in bytes, or zero when unavailable.</param>
        /// <param name="applicationWorkingSetBytes">The application process working set in bytes, or zero when unavailable.</param>
        internal SystemMetricsSample(DateTime sampledAtUtc, string machineName, double cpuUsagePercent, long systemTotalRamBytes, long systemAvailableRamBytes, long applicationWorkingSetBytes)
        {
            fSampledAtUtc = sampledAtUtc;
            fMachineName = machineName;
            fCpuUsagePercent = cpuUsagePercent;
            fSystemTotalRamBytes = systemTotalRamBytes;
            fSystemAvailableRamBytes = systemAvailableRamBytes;
            fApplicationWorkingSetBytes = applicationWorkingSetBytes;
        }

        /// <summary>The UTC time at which sampling began.</summary>
        public DateTime SampledAtUtc
        {
            get
            {
                return fSampledAtUtc;
            }
        }

        /// <summary>The machine running the application.</summary>
        public string MachineName
        {
            get
            {
                return fMachineName;
            }
        }

        /// <summary>Average host CPU usage since the previous CPU measurement, or zero when unavailable.</summary>
        public double CpuUsagePercent
        {
            get
            {
                return fCpuUsagePercent;
            }
        }

        /// <summary>Total physical RAM in bytes, or zero when unavailable.</summary>
        public long SystemTotalRamBytes
        {
            get
            {
                return fSystemTotalRamBytes;
            }
        }

        /// <summary>Physical RAM available to applications in bytes, or zero when unavailable.</summary>
        public long SystemAvailableRamBytes
        {
            get
            {
                return fSystemAvailableRamBytes;
            }
        }

        /// <summary>Physical RAM mapped to the application process in bytes, or zero when unavailable.</summary>
        public long ApplicationWorkingSetBytes
        {
            get
            {
                return fApplicationWorkingSetBytes;
            }
        }
    }
}
