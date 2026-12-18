using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace Sora {
    /// <summary>
    /// Whole-machine memory and primary discrete GPU telemetry.
    /// RAM comes from GlobalMemoryStatusEx, the primary adapter (name, dedicated VRAM, LUID)
    /// from DXGI, and live VRAM usage / GPU utilization from English PDH GPU counters whose
    /// instance names are aligned with that adapter's LUID. No WMI queries are used.
    /// </summary>
    public static class Hardware {
        static readonly object Sync = new object();
        static IntPtr _query = IntPtr.Zero;
        static IntPtr _adapterMemoryCounter = IntPtr.Zero;
        static IntPtr _engineCounter = IntPtr.Zero;
        static bool _queryInit;
        static string _adapterMemoryError;
        static string _engineError;
        static bool _collectedOnce;
        static int _lastCollectTick;
        static long? _cachedVramUsed;
        static double? _cachedGpuPercent;
        static string _cachedEngine;
        const int MinCollectIntervalMs = 200;
        const int FirstSampleWaitMs = 400;

        static readonly Regex AdapterLuidPattern = new Regex(
            @"luid_0x([0-9a-fA-F]{8})_0x([0-9a-fA-F]{8})",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        static readonly Regex EngineInstancePattern = new Regex(
            @"^pid_\d+_luid_0x([0-9a-fA-F]{8})_0x([0-9a-fA-F]{8})_phys_\d+_(eng_\d+_engtype_(.+))$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        sealed class Adapter {
            public string Name;
            public long DedicatedVideoMemory;
            public uint LuidHigh;
            public uint LuidLow;
        }

        /// <summary>Returns one snapshot; values that cannot be read are null. Thread-safe.</summary>
        public static Dictionary<string, object> Sample() {
            var values = new Dictionary<string, object>();
            values["gpu_name"] = null;
            values["gpu_percent"] = null;
            values["engine"] = null;
            values["vram_used_bytes"] = null;
            values["vram_total_bytes"] = null;
            values["ram_used_bytes"] = null;
            values["ram_total_bytes"] = null;
            var errors = new List<string>();
            lock (Sync) {
                SampleRam(values, errors);
                Adapter adapter = ReadPrimaryAdapter(errors);
                if (adapter != null) {
                    values["gpu_name"] = adapter.Name;
                    values["vram_total_bytes"] = adapter.DedicatedVideoMemory;
                    SampleGpu(adapter, values, errors);
                }
            }
            if (errors.Count > 0) values["error"] = string.Join("; ", errors.ToArray());
            return values;
        }

        static void SampleRam(Dictionary<string, object> values, List<string> errors) {
            try {
                MEMORYSTATUSEX mem = new MEMORYSTATUSEX();
                mem.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
                if (GlobalMemoryStatusEx(ref mem)) {
                    values["ram_total_bytes"] = (long)mem.ullTotalPhys;
                    values["ram_used_bytes"] = (long)(mem.ullTotalPhys - mem.ullAvailPhys);
                } else {
                    errors.Add("GlobalMemoryStatusEx failed: " + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture));
                }
            } catch (Exception e) {
                errors.Add("RAM: " + e.Message);
            }
        }

        // ---------------------------------------------------------------- DXGI

        static Adapter ReadPrimaryAdapter(List<string> errors) {
            IDXGIFactory1 factory = null;
            try {
                Guid iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
                int hr = CreateDXGIFactory1(ref iid, out factory);
                if (hr < 0 || factory == null) {
                    errors.Add("CreateDXGIFactory1 failed: 0x" + hr.ToString("X8", CultureInfo.InvariantCulture));
                    return null;
                }
                Adapter best = null;
                for (uint index = 0; ; index++) {
                    IDXGIAdapter1 adapter = null;
                    try {
                        int er = factory.EnumAdapters1(index, out adapter);
                        if (er < 0 || adapter == null) break;
                        DXGI_ADAPTER_DESC1 desc;
                        if (adapter.GetDesc1(out desc) < 0) continue;
                        if ((desc.Flags & 2) != 0) continue; // software adapter
                        long dedicated = unchecked((long)desc.DedicatedVideoMemory.ToUInt64());
                        if (dedicated <= 0) continue;
                        if (best == null || dedicated > best.DedicatedVideoMemory) {
                            best = new Adapter();
                            best.Name = (desc.Description ?? "").Trim();
                            best.DedicatedVideoMemory = dedicated;
                            best.LuidHigh = unchecked((uint)desc.AdapterLuid.HighPart);
                            best.LuidLow = desc.AdapterLuid.LowPart;
                        }
                    } finally {
                        if (adapter != null) Marshal.ReleaseComObject(adapter);
                    }
                }
                if (best == null) errors.Add("DXGI: no adapter with dedicated video memory");
                return best;
            } catch (Exception e) {
                errors.Add("DXGI: " + e.Message);
                return null;
            } finally {
                if (factory != null) Marshal.ReleaseComObject(factory);
            }
        }

        // ---------------------------------------------------------------- PDH

        static void EnsurePdh() {
            if (_queryInit) return;
            _queryInit = true;
            try {
                IntPtr query;
                uint st = PdhOpenQueryW(null, IntPtr.Zero, out query);
                if (st != 0) {
                    _adapterMemoryError = "PdhOpenQuery failed: 0x" + st.ToString("X8", CultureInfo.InvariantCulture);
                    _engineError = _adapterMemoryError;
                    return;
                }
                _query = query;
                IntPtr memCounter, engCounter;
                uint stMem = PdhAddEnglishCounterW(_query, "\\GPU Adapter Memory(*)\\Dedicated Usage", IntPtr.Zero, out memCounter);
                if (stMem == 0) _adapterMemoryCounter = memCounter;
                else _adapterMemoryError = "GPU Adapter Memory counter unavailable: 0x" + stMem.ToString("X8", CultureInfo.InvariantCulture);
                uint stEng = PdhAddEnglishCounterW(_query, "\\GPU Engine(*)\\Utilization Percentage", IntPtr.Zero, out engCounter);
                if (stEng == 0) _engineCounter = engCounter;
                else _engineError = "GPU Engine counter unavailable: 0x" + stEng.ToString("X8", CultureInfo.InvariantCulture);
                if (_adapterMemoryCounter == IntPtr.Zero && _engineCounter == IntPtr.Zero) {
                    PdhCloseQuery(_query);
                    _query = IntPtr.Zero;
                }
            } catch (Exception e) {
                _adapterMemoryError = "PDH init: " + e.Message;
                _engineError = _adapterMemoryError;
                if (_query != IntPtr.Zero) {
                    try { PdhCloseQuery(_query); } catch { }
                    _query = IntPtr.Zero;
                }
            }
        }

        static void SampleGpu(Adapter adapter, Dictionary<string, object> values, List<string> errors) {
            EnsurePdh();
            if (_query == IntPtr.Zero) {
                if (_adapterMemoryError != null) errors.Add(_adapterMemoryError);
                if (_engineError != null && _engineError != _adapterMemoryError) errors.Add(_engineError);
                return;
            }
            int now = Environment.TickCount;
            int elapsed = unchecked(now - _lastCollectTick);
            bool reuse = _collectedOnce && elapsed >= 0 && elapsed < MinCollectIntervalMs;
            if (!reuse) {
                uint st = PdhCollectQueryData(_query);
                if (st == 0 && !_collectedOnce) {
                    Thread.Sleep(FirstSampleWaitMs); // rate counters need a second sample
                    st = PdhCollectQueryData(_query);
                }
                if (st != 0) {
                    errors.Add("PdhCollectQueryData failed: 0x" + st.ToString("X8", CultureInfo.InvariantCulture));
                    _cachedVramUsed = null;
                    _cachedGpuPercent = null;
                    _cachedEngine = null;
                } else {
                    _collectedOnce = true;
                    long? vramUsed = ReadDedicatedUsage(adapter, errors);
                    double? percent;
                    string engine;
                    ReadBusiestEngine(adapter, errors, out percent, out engine);
                    _cachedVramUsed = vramUsed;
                    _cachedGpuPercent = percent;
                    _cachedEngine = engine;
                    _lastCollectTick = Environment.TickCount;
                }
            }
            values["vram_used_bytes"] = _cachedVramUsed;
            values["gpu_percent"] = _cachedGpuPercent;
            values["engine"] = _cachedEngine;
        }

        static long? ReadDedicatedUsage(Adapter adapter, List<string> errors) {
            if (_adapterMemoryCounter == IntPtr.Zero) {
                if (_adapterMemoryError != null) errors.Add(_adapterMemoryError);
                return null;
            }
            string error;
            List<KeyValuePair<string, double>> items = ReadCounterArray(_adapterMemoryCounter, out error);
            if (items == null) {
                if (error != null) errors.Add(error);
                return null;
            }
            double total = 0;
            bool found = false;
            foreach (KeyValuePair<string, double> item in items) {
                uint hi, lo;
                if (!TryParseLuid(item.Key, out hi, out lo)) continue;
                if (hi != adapter.LuidHigh || lo != adapter.LuidLow) continue;
                total += item.Value;
                found = true;
            }
            if (!found) return null;
            if (total < 0) total = 0;
            return (long)Math.Round(total);
        }

        static void ReadBusiestEngine(Adapter adapter, List<string> errors, out double? percent, out string engine) {
            percent = null;
            engine = null;
            if (_engineCounter == IntPtr.Zero) {
                if (_engineError != null) errors.Add(_engineError);
                return;
            }
            string error;
            List<KeyValuePair<string, double>> items = ReadCounterArray(_engineCounter, out error);
            if (items == null) {
                if (error != null) errors.Add(error);
                return;
            }
            var sums = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, double> item in items) {
                Match m = EngineInstancePattern.Match(item.Key);
                if (!m.Success) continue;
                uint hi, lo;
                if (!TryParseHex(m.Groups[1].Value, out hi) || !TryParseHex(m.Groups[2].Value, out lo)) continue;
                if (hi != adapter.LuidHigh || lo != adapter.LuidLow) continue; // only the selected adapter
                string engKey = m.Groups[3].Value; // e.g. eng_0_engtype_3d: same engine name across PIDs
                double current;
                sums.TryGetValue(engKey, out current);
                sums[engKey] = current + item.Value;
                types[engKey] = m.Groups[4].Value;
            }
            double best = double.MinValue;
            string bestKey = null;
            foreach (KeyValuePair<string, double> sum in sums) {
                if (sum.Value > best) {
                    best = sum.Value;
                    bestKey = sum.Key;
                }
            }
            if (bestKey == null) return;
            if (best < 0) best = 0;
            if (best > 100) best = 100;
            percent = best;
            engine = PrettyEngine(types[bestKey]);
        }

        static List<KeyValuePair<string, double>> ReadCounterArray(IntPtr counter, out string error) {
            error = null;
            var items = new List<KeyValuePair<string, double>>();
            const uint PDH_MORE_DATA = 0x800007D2;
            const uint format = 0x00000200 | 0x00008000; // PDH_FMT_DOUBLE | PDH_FMT_NOCAP100
            uint size = 0, count = 0;
            uint st = PdhGetFormattedCounterArrayW(counter, format, ref size, ref count, IntPtr.Zero);
            if (st != 0 && st != PDH_MORE_DATA) {
                error = "PdhGetFormattedCounterArray failed: 0x" + st.ToString("X8", CultureInfo.InvariantCulture);
                return null;
            }
            if (size == 0 || count == 0) return items;
            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try {
                uint st2 = PdhGetFormattedCounterArrayW(counter, format, ref size, ref count, buffer);
                if (st2 != 0) {
                    error = "PdhGetFormattedCounterArray failed: 0x" + st2.ToString("X8", CultureInfo.InvariantCulture);
                    return null;
                }
                int itemSize = Marshal.SizeOf(typeof(PDH_FMT_COUNTERVALUE_ITEM));
                for (uint i = 0; i < count; i++) {
                    IntPtr p = new IntPtr(buffer.ToInt64() + (long)i * itemSize);
                    PDH_FMT_COUNTERVALUE_ITEM item = (PDH_FMT_COUNTERVALUE_ITEM)Marshal.PtrToStructure(p, typeof(PDH_FMT_COUNTERVALUE_ITEM));
                    if (item.FmtValue.CStatus != 0 && item.FmtValue.CStatus != 1) continue; // valid / new data only
                    double v = item.FmtValue.doubleValue;
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (item.szName == IntPtr.Zero) continue;
                    string name = Marshal.PtrToStringUni(item.szName);
                    if (!string.IsNullOrEmpty(name)) items.Add(new KeyValuePair<string, double>(name, v));
                }
                return items;
            } finally {
                Marshal.FreeHGlobal(buffer);
            }
        }

        // ---------------------------------------------------------------- helpers

        static bool TryParseLuid(string instanceName, out uint high, out uint low) {
            high = 0;
            low = 0;
            Match m = AdapterLuidPattern.Match(instanceName);
            if (!m.Success) return false;
            return TryParseHex(m.Groups[1].Value, out high) && TryParseHex(m.Groups[2].Value, out low);
        }

        static bool TryParseHex(string text, out uint value) {
            return uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }

        static string PrettyEngine(string engType) {
            if (string.IsNullOrEmpty(engType)) return null;
            string trimmed = engType.Trim();
            if (string.Equals(trimmed, "3d", StringComparison.OrdinalIgnoreCase)) return "3D";
            if (string.Equals(trimmed, "2d", StringComparison.OrdinalIgnoreCase)) return "2D";
            string[] words = trimmed.Split(' ');
            for (int i = 0; i < words.Length; i++) {
                if (words[i].Length == 0) continue;
                words[i] = char.ToUpperInvariant(words[i][0]) + words[i].Substring(1);
            }
            return string.Join(" ", words);
        }

        // ---------------------------------------------------------------- native

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct LUID {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DXGI_ADAPTER_DESC1 {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Description;
            public uint VendorId;
            public uint DeviceId;
            public uint SubSysId;
            public uint Revision;
            public UIntPtr DedicatedVideoMemory;
            public UIntPtr DedicatedSystemMemory;
            public UIntPtr SharedSystemMemory;
            public LUID AdapterLuid;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PDH_FMT_COUNTERVALUE {
            public uint CStatus;
            public double doubleValue;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PDH_FMT_COUNTERVALUE_ITEM {
            public IntPtr szName;
            public PDH_FMT_COUNTERVALUE FmtValue;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [DllImport("dxgi.dll", ExactSpelling = true)]
        static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1 factory);

        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIFactory1 {
            [PreserveSig] int SetPrivateData(ref Guid name, uint dataSize, IntPtr pData);
            [PreserveSig] int SetPrivateDataInterface(ref Guid name, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            [PreserveSig] int GetPrivateData(ref Guid name, ref uint dataSize, IntPtr pData);
            [PreserveSig] int GetParent(ref Guid riid, out IntPtr parent);
            [PreserveSig] int EnumAdapters(uint index, out IntPtr adapter);
            [PreserveSig] int MakeWindowAssociation(IntPtr hwnd, uint flags);
            [PreserveSig] int GetWindowAssociation(out IntPtr hwnd);
            [PreserveSig] int CreateSwapChain([MarshalAs(UnmanagedType.IUnknown)] object device, IntPtr desc, out IntPtr swapChain);
            [PreserveSig] int CreateSoftwareAdapter(IntPtr module, out IntPtr adapter);
            [PreserveSig] int EnumAdapters1(uint index, [MarshalAs(UnmanagedType.Interface)] out IDXGIAdapter1 adapter);
            [PreserveSig] int IsCurrent();
        }

        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIAdapter1 {
            [PreserveSig] int SetPrivateData(ref Guid name, uint dataSize, IntPtr pData);
            [PreserveSig] int SetPrivateDataInterface(ref Guid name, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            [PreserveSig] int GetPrivateData(ref Guid name, ref uint dataSize, IntPtr pData);
            [PreserveSig] int GetParent(ref Guid riid, out IntPtr parent);
            [PreserveSig] int EnumOutputs(uint index, out IntPtr output);
            [PreserveSig] int GetDesc(out IntPtr desc);
            [PreserveSig] int CheckInterfaceSupport(ref Guid name, out long umdVersion);
            [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 desc);
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhOpenQueryW(string dataSource, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, ref uint itemCount, IntPtr itemBuffer);

        [DllImport("pdh.dll")]
        static extern uint PdhCloseQuery(IntPtr query);
    }
}
