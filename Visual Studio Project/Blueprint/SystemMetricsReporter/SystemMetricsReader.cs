// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Microsoft.Win32.SafeHandles;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace Blueprint.SystemMetricsReporter
{
    /// <summary>Reads aggregate CPU usage and physical memory on Windows and Linux.</summary>
    internal sealed class SystemMetricsReader : IDisposable
    {
        private const uint PDH_FMT_DOUBLE = 0x00000200;
        private const string WINDOWS_CPU_COUNTER_PATH = @"\Processor Information(_Total)\% Processor Time";
        private const int BYTES_PER_KIBIBYTE = 1024;
        private WindowsCpuQueryHandle? fWindowsCpuQuery;
        private nint fWindowsCpuCounter;
        private (ulong Total, ulong Idle)? fPreviousCpuTimes;

        /// <summary>Samples the host CPU and computes its usage since the previous measurement.</summary>
        /// <returns>CPU usage as a percentage, or null when the counter or a comparison sample is unavailable.</returns>
        internal double? ReadCpuUsage()
        {
            if (OperatingSystem.IsWindows())
            {
                if (GetActiveProcessorGroupCount() == 1)
                {
                    return CalculateCpuUsage(GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user)
                        ? (ToTicks(kernel) + ToTicks(user), ToTicks(idle)) : null);
                }

                return ReadWindowsCpuCounter();
            }

            return OperatingSystem.IsLinux() ? CalculateCpuUsage(ReadLinuxCpuTimes()) : null;
        }

        /// <summary>Reads the total and available physical RAM.</summary>
        /// <returns>The total and available byte counts, or null when the operating system cannot provide them.</returns>
        internal static (long TotalBytes, long AvailableBytes)? ReadSystemRam()
        {
            if (OperatingSystem.IsWindows())
            {
                WindowsMemoryStatus status = new WindowsMemoryStatus();
                status.Length = (uint)Marshal.SizeOf<WindowsMemoryStatus>();
                if (GlobalMemoryStatusEx(ref status) && status.TotalPhysicalBytes > 0 && status.TotalPhysicalBytes <= long.MaxValue &&
                    status.AvailablePhysicalBytes <= status.TotalPhysicalBytes)
                {
                    return ((long)status.TotalPhysicalBytes, (long)status.AvailablePhysicalBytes);
                }

                return null;
            }

            return OperatingSystem.IsLinux() ? ReadLinuxRam() : null;
        }

        /// <summary>Reads the aggregate Windows processor counter across processor groups.</summary>
        /// <returns>CPU usage as a percentage, or null when there is no usable value.</returns>
        private double? ReadWindowsCpuCounter()
        {
            if (fWindowsCpuQuery == null)
            {
                uint status = PdhOpenQuery(null, 0, out WindowsCpuQueryHandle query);
                if (status != 0 || PdhAddEnglishCounter(query, WINDOWS_CPU_COUNTER_PATH, 0, out fWindowsCpuCounter) != 0)
                {
                    query.Dispose();
                    return null;
                }

                fWindowsCpuQuery = query;
            }

            if (PdhCollectQueryData(fWindowsCpuQuery) != 0 ||
                PdhGetFormattedCounterValue(fWindowsCpuCounter, PDH_FMT_DOUBLE, 0, out WindowsCounterValue counter) != 0 ||
                counter.Status > 1 || !double.IsFinite(counter.Value))
            {
                return null;
            }

            return Math.Clamp(counter.Value, 0, 100);
        }

        /// <summary>Computes CPU usage from consecutive sets of aggregate timing counters.</summary>
        /// <param name="current">The latest total and idle times, or null when the counters could not be read.</param>
        /// <returns>CPU usage as a percentage, or null when the counters cannot be compared.</returns>
        private double? CalculateCpuUsage((ulong Total, ulong Idle)? current)
        {
            (ulong Total, ulong Idle)? previous = fPreviousCpuTimes;
            fPreviousCpuTimes = current;
            if (current == null || previous == null || current.Value.Total <= previous.Value.Total || current.Value.Idle < previous.Value.Idle)
            {
                return null;
            }

            ulong elapsed = current.Value.Total - previous.Value.Total;
            ulong idleElapsed = current.Value.Idle - previous.Value.Idle;
            return idleElapsed <= elapsed ? (elapsed - idleElapsed) * 100.0 / elapsed : null;
        }

        /// <summary>Combines the two halves of a Windows timing counter.</summary>
        /// <param name="time">The native file time containing the counter.</param>
        /// <returns>The number of elapsed 100-nanosecond intervals.</returns>
        private static ulong ToTicks(FILETIME time)
        {
            return ((ulong)(uint)time.dwHighDateTime << 32) | (uint)time.dwLowDateTime;
        }

        /// <summary>Reads aggregate CPU times from the Linux kernel.</summary>
        /// <returns>The total and idle times, or null when the counters cannot be read.</returns>
        private static (ulong Total, ulong Idle)? ReadLinuxCpuTimes()
        {
            try
            {
                using (StreamReader reader = File.OpenText("/proc/stat"))
                {
                    string[]? fields = reader.ReadLine()?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (fields == null || fields.Length < 9 || fields[0] != "cpu")
                    {
                        return null;
                    }

                    // The guest counters are already included in user and nice time.
                    ulong total = 0;
                    ulong idle = 0;
                    for (int index = 1; index <= 8; index++)
                    {
                        if (!ulong.TryParse(fields[index], NumberStyles.None, CultureInfo.InvariantCulture, out ulong ticks))
                        {
                            return null;
                        }

                        total += ticks;
                        if (index is 4 or 5)
                        {
                            idle += ticks;
                        }
                    }

                    return (total, idle);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>Reads the Linux kernel's MemTotal and MemAvailable values in bytes.</summary>
        /// <returns>The total and available byte counts, or null when the kernel values cannot be read.</returns>
        private static (long TotalBytes, long AvailableBytes)? ReadLinuxRam()
        {
            try
            {
                long total = 0;
                long? available = null;
                foreach (string line in File.ReadLines("/proc/meminfo"))
                {
                    string[] fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (fields.Length != 3 || fields[0] is not ("MemTotal:" or "MemAvailable:") || fields[2] != "kB" ||
                        !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out long kibibytes) ||
                        kibibytes > long.MaxValue / BYTES_PER_KIBIBYTE)
                    {
                        continue;
                    }

                    if (fields[0] == "MemTotal:")
                    {
                        total = kibibytes * BYTES_PER_KIBIBYTE;
                    }
                    else
                    {
                        available = kibibytes * BYTES_PER_KIBIBYTE;
                    }

                    if (total > 0 && available.HasValue)
                    {
                        return available.Value <= total ? (total, available.Value) : null;
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }

            return null;
        }

        /// <summary>Releases the Windows CPU query and its counter.</summary>
        public void Dispose()
        {
            fWindowsCpuQuery?.Dispose();
            fWindowsCpuQuery = null;
        }

        /// <summary>Queries the current Windows physical memory status.</summary>
        /// <param name="status">The memory status structure with its length set.</param>
        /// <returns>Whether Windows populated the structure.</returns>
        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref WindowsMemoryStatus status);

        /// <summary>Counts the active processor groups so that CPU measurements cover the whole machine.</summary>
        /// <returns>The number of groups, or zero on failure.</returns>
        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern ushort GetActiveProcessorGroupCount();

        /// <summary>Reads processor times for a Windows host with a single processor group.</summary>
        /// <param name="idle">The time spent idle.</param>
        /// <param name="kernel">The time spent in kernel mode, including idle time.</param>
        /// <param name="user">The time spent in user mode.</param>
        /// <returns>Whether Windows populated the timing values.</returns>
        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

        /// <summary>Opens a Windows performance data query.</summary>
        /// <param name="dataSource">An optional data source for the query.</param>
        /// <param name="userData">The caller's optional data associated with the query.</param>
        /// <param name="query">The query handle returned by Windows.</param>
        /// <returns>The native status code.</returns>
        [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint PdhOpenQuery(string? dataSource, nuint userData, out WindowsCpuQueryHandle query);

        /// <summary>Adds a counter using its English name across Windows locales.</summary>
        /// <param name="query">The query that owns the counter.</param>
        /// <param name="path">The counter path.</param>
        /// <param name="userData">The caller's optional data associated with the counter.</param>
        /// <param name="counter">The counter handle returned by Windows.</param>
        /// <returns>The native status code.</returns>
        [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint PdhAddEnglishCounter(WindowsCpuQueryHandle query, string path, nuint userData, out nint counter);

        /// <summary>Collects a sample from the counters in a Windows query.</summary>
        /// <param name="query">The query to sample.</param>
        /// <returns>The native status code.</returns>
        [DllImport("pdh.dll", ExactSpelling = true)]
        private static extern uint PdhCollectQueryData(WindowsCpuQueryHandle query);

        /// <summary>Reads the formatted Windows counter value.</summary>
        /// <param name="counter">The counter to read.</param>
        /// <param name="format">The requested native format.</param>
        /// <param name="type">An optional pointer for the counter type.</param>
        /// <param name="value">The returned counter status and value.</param>
        /// <returns>The native status code.</returns>
        [DllImport("pdh.dll", ExactSpelling = true)]
        private static extern uint PdhGetFormattedCounterValue(nint counter, uint format, nint type, out WindowsCounterValue value);

        /// <summary>Owns the Windows performance query and its registered counters.</summary>
        private sealed class WindowsCpuQueryHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            /// <summary>Creates a handle for native marshalling.</summary>
            public WindowsCpuQueryHandle() : base(true)
            {
            }

            /// <summary>Closes the query and releases all of its counters.</summary>
            /// <returns>Whether Windows closed the query successfully.</returns>
            protected override bool ReleaseHandle()
            {
                return PdhCloseQuery(handle) == 0;
            }

            /// <summary>Closes a native performance query.</summary>
            /// <param name="query">The native query handle.</param>
            /// <returns>The native status code.</returns>
            [DllImport("pdh.dll", ExactSpelling = true)]
            private static extern uint PdhCloseQuery(nint query);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowsMemoryStatus
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhysicalBytes;
            public ulong AvailablePhysicalBytes;
            public ulong TotalPageFileBytes;
            public ulong AvailablePageFileBytes;
            public ulong TotalVirtualBytes;
            public ulong AvailableVirtualBytes;
            public ulong AvailableExtendedVirtualBytes;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct WindowsCounterValue
        {
            [FieldOffset(0)]
            public uint Status;

            [FieldOffset(8)]
            public double Value;
        }
    }
}
