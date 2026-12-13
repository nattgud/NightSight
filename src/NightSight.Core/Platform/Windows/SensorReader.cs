using LibreHardwareMonitor.Hardware;
using Serilog;
using NightSight.Core.Monitoring;
using NightSight.Core.Platform;

namespace NightSight.Core.Platform.Windows;

/// <summary>
/// Temperaturer och grafikkortsbelastning. Använder LibreHardwareMonitor (endast processor och
/// grafikkort, aldrig minnesmodulerna) och NVML för NVIDIA-kortens strypningsorsaker.
/// Allt som inte går att läsa blir null – läsningen kastar aldrig fel.
/// </summary>
public sealed class SensorReader : ISensorReader
{
    private readonly object _gate = new();
    private Computer? _computer;
    private bool _lhmFailed;
    private IntPtr _nvDevice;
    private bool _nvInitialized;
    private bool _nvFailed;
    private int _cpuTempMisses;
    private bool _skipCpu;

    public SensorReader()
    {
        // LHM öppnas i bakgrunden eftersom det kan ta någon sekund.
        Task.Run(OpenLhm);
    }

    private void OpenLhm()
    {
        try
        {
            var c = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMemoryEnabled = false,
                // Moderkortet behövs för fläktarna, men uppdateras bara när fläktarna visas.
                IsMotherboardEnabled = true,
                IsStorageEnabled = false,
                IsNetworkEnabled = false,
                IsControllerEnabled = false,
                IsPsuEnabled = false,
                IsBatteryEnabled = false,
            };
            c.Open();
            lock (_gate) _computer = c;
        }
        catch (Exception ex)
        {
            _lhmFailed = true;
            Log.Information(ex, "Sensorer via LibreHardwareMonitor kunde inte läsas");
        }
    }

    public SensorSnapshot Read()
    {
        double? cpuTemp = null, gpuTemp = null, gpuLoad = null;
        bool? throttle = null;

        // NVML först: fungerar det behöver NVIDIA-kortet inte läsas en gång till via LHM.
        var nv = ReadNvml();

        // Utökad läsning (om användaren har aktiverat den) kan läsa processorns riktiga temperatur.
        var extended = SensorsHelper.Read(all: false);
        cpuTemp = extended?.CpuTempC;

        lock (_gate)
        {
            if (_computer is not null && !_lhmFailed)
            {
                try
                {
                    foreach (var hw in _computer.Hardware)
                    {
                        // Resurssnålt: hoppa över delar som inte ger något.
                        if (hw.HardwareType == HardwareType.Cpu && (_skipCpu || cpuTemp is not null)) continue;
                        if (hw.HardwareType == HardwareType.Motherboard) continue;
                        if (hw.HardwareType == HardwareType.GpuNvidia && nv is { Temp: not null, Util: not null }) continue;
                        hw.Update();
                        switch (hw.HardwareType)
                        {
                            case HardwareType.Cpu:
                                var ct = PickCpuTemp(hw.Sensors);
                                cpuTemp ??= ct;
                                // Utan drivrutinsstöd ger processorn aldrig temperatur – sluta fråga efter en stund.
                                if (ct is null && ++_cpuTempMisses >= 6) _skipCpu = true;
                                else if (ct is not null) _cpuTempMisses = 0;
                                break;
                            case HardwareType.GpuNvidia:
                            case HardwareType.GpuAmd:
                            case HardwareType.GpuIntel:
                                // Ett separat kort prioriteras framför den inbyggda grafiken.
                                var t = PickSensor(hw.Sensors, SensorType.Temperature, "GPU Core");
                                var l = PickSensor(hw.Sensors, SensorType.Load, "GPU Core");
                                var discrete = hw.HardwareType != HardwareType.GpuIntel;
                                if (discrete || gpuTemp is null) gpuTemp = Valid(t) ?? gpuTemp;
                                if (discrete || gpuLoad is null) gpuLoad = l ?? gpuLoad;
                                break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Debug(ex, "Sensorläsning misslyckades");
                }
            }
        }

        // NVML: pålitligare temperatur/belastning, grafikminne och strypningsorsak för NVIDIA.
        double? vramUsed = null, vramTotal = null;
        if (nv is not null)
        {
            gpuTemp = nv.Value.Temp ?? gpuTemp;
            gpuLoad = nv.Value.Util ?? gpuLoad;
            throttle = nv.Value.Thermal;
            vramUsed = nv.Value.VramUsedMb;
            vramTotal = nv.Value.VramTotalMb;
        }
        return new SensorSnapshot(Valid(cpuTemp), Valid(gpuTemp), gpuLoad, throttle, vramUsed, vramTotal, extended?.CpuLimitC);
    }

    public SensorReport? ReadExtended() => SensorsHelper.Read(all: true);

    public IReadOnlyList<FanReading> ReadFans()
    {
        var list = new List<FanReading>();
        lock (_gate)
        {
            if (_computer is null || _lhmFailed) return list;
            try
            {
                foreach (var hw in _computer.Hardware)
                {
                    if (hw.HardwareType is not (HardwareType.Motherboard or HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)) continue;
                    hw.Update();
                    foreach (var sub in hw.SubHardware) sub.Update();
                    foreach (var s in hw.Sensors.Concat(hw.SubHardware.SelectMany(x => x.Sensors)))
                    {
                        if (s.Value is not { } v) continue;
                        // Fläktar som står still med 0 RPM och inte finns visas inte; "0 RPM" på en grafikkortsfläkt är vanligt i vila och visas.
                        if (s.SensorType == SensorType.Fan && v is >= 0 and < 30000)
                        {
                            if (v == 0 && hw.HardwareType == HardwareType.Motherboard) continue;
                            list.Add(new FanReading(hw.Name, s.Name, v, null));
                        }
                        else if (s.SensorType == SensorType.Control && v is >= 0 and <= 100 && hw.HardwareType != HardwareType.Motherboard)
                        {
                            list.Add(new FanReading(hw.Name, s.Name, null, v));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Fläktar kunde inte läsas");
            }
        }
        return list;
    }

    public IReadOnlyList<(string Device, string Name, double Mhz)> ReadClocks()
    {
        var list = new List<(string, string, double)>();
        lock (_gate)
        {
            if (_computer is null || _lhmFailed) return list;
            try
            {
                foreach (var hw in _computer.Hardware)
                {
                    if (hw.HardwareType is not (HardwareType.Cpu or HardwareType.GpuAmd or HardwareType.GpuIntel)) continue;
                    hw.Update();
                    foreach (var s in hw.Sensors)
                    {
                        if (s.SensorType != SensorType.Clock || s.Value is not { } v || v <= 0 || v > 10000) continue;
                        // Processorn: bara högsta kärnklockan, inte en rad per kärna.
                        if (hw.HardwareType == HardwareType.Cpu) continue;
                        list.Add((hw.Name, s.Name, v));
                    }
                    if (hw.HardwareType == HardwareType.Cpu)
                    {
                        var cores = hw.Sensors.Where(s => s.SensorType == SensorType.Clock && s.Name.StartsWith("Core", StringComparison.OrdinalIgnoreCase) && s.Value is > 0 and < 10000)
                            .Select(s => (double)s.Value!.Value).ToList();
                        if (cores.Count > 0) list.Add((hw.Name, "Max core", cores.Max()));
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Klockfrekvenser kunde inte läsas");
            }
        }
        return list;
    }

    internal static double? PickCpuTemp(IEnumerable<ISensor> sensors)
    {
        var temps = sensors.Where(s => s.SensorType == SensorType.Temperature && s.Value is not null).ToList();
        string[] preferred = { "CPU Package", "Core (Tctl/Tdie)", "Core (Tdie)", "Core (Tctl)", "Core Max", "Core Average" };
        foreach (var name in preferred)
        {
            var s = temps.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (s?.Value is { } v && Valid(v) is not null) return v;
        }
        return Valid(temps.Where(s => s.Name.StartsWith("Core", StringComparison.OrdinalIgnoreCase)).Select(s => (double?)s.Value).Max());
    }

    private static double? PickSensor(IEnumerable<ISensor> sensors, SensorType type, string name) =>
        sensors.FirstOrDefault(s => s.SensorType == type && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;

    /// <summary>Orimliga värden (fel i sensorn) räknas som okända.</summary>
    internal static double? Valid(double? t) => t is > 5 and < 125 ? t : null;

    private (double? Temp, double? Util, bool? Thermal, double? VramUsedMb, double? VramTotalMb)? ReadNvml()
    {
        if (_nvFailed) return null;
        try
        {
            if (!_nvInitialized)
            {
                if (NvmlGpuApi.nvmlInit_v2() != 0 || NvmlGpuApi.nvmlDeviceGetCount_v2(out var count) != 0 || count == 0
                    || NvmlGpuApi.nvmlDeviceGetHandleByIndex_v2(0, out _nvDevice) != 0)
                {
                    _nvFailed = true;
                    return null;
                }
                _nvInitialized = true;
            }
            double? temp = NvmlGpuApi.nvmlDeviceGetTemperature(_nvDevice, 0, out var t) == 0 ? t : null;
            double? util = NvmlGpuApi.nvmlDeviceGetUtilizationRates(_nvDevice, out var u) == 0 ? u.gpu : null;
            bool? thermal = null;
            try
            {
                if (NvmlGpuApi.nvmlDeviceGetCurrentClocksThrottleReasons(_nvDevice, out var r) == 0)
                    thermal = NvmlGpuApi.SlowedByHeat(_nvDevice, r, (int?)temp);
            }
            catch (EntryPointNotFoundException)
            {
            }
            double? used = null, total = null;
            if (NvmlGpuApi.nvmlDeviceGetMemoryInfo(_nvDevice, out var mem) == 0 && mem.total > 0)
            {
                used = mem.used / 1048576.0;
                total = mem.total / 1048576.0;
            }
            return (temp, util, thermal, used, total);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            _nvFailed = true;
            return null;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "NVML-läsning misslyckades");
            return null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            try { _computer?.Close(); } catch { /* stängning får inte krascha */ }
            _computer = null;
        }
        if (_nvInitialized)
        {
            try { NvmlGpuApi.nvmlShutdown(); } catch { }
            _nvInitialized = false;
        }
    }
}
