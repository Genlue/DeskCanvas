using Windows.Devices.Bluetooth;
using Windows.Devices.Radios;

namespace DeskCanvas.DataSources.Bluetooth;

/// <summary>本机蓝牙适配器诊断快照（用于无硬件/蓝牙关闭时的降级说明）。</summary>
public sealed record BluetoothAdapterInfo(
    bool HasAdapter,
    bool IsEnabled,
    bool IsLowEnergySupported,
    bool IsClassicSupported,
    string? RadioName,
    string? Error,
    bool IsEnabledKnown = true)
{
    public string Summary
    {
        get
        {
            if (!HasAdapter)
                return $"未检测到可用蓝牙适配器{(string.IsNullOrEmpty(Error) ? string.Empty : "：" + Error)}";
            var transport = (IsClassicSupported, IsLowEnergySupported) switch
            {
                (true, true) => "经典蓝牙 + BLE",
                (true, false) => "仅经典蓝牙",
                (false, true) => "仅 BLE",
                _ => "未知传输能力",
            };
            var name = string.IsNullOrWhiteSpace(RadioName) ? "蓝牙适配器" : RadioName;
            if (!IsEnabledKnown) return $"{name}：开关状态未知（Radio API 不可用），支持 {transport}";
            return $"{name}：{(IsEnabled ? "已开启" : "已关闭")}，支持 {transport}";
        }
    }
}

/// <summary>
/// 只读的蓝牙适配器诊断：不抛出异常。无蓝牙硬件或无线电被禁用时，数据源会降级为空设备列表，
/// 并可通过本诊断给出明确原因。
/// </summary>
public static class BluetoothAdapterDiagnostics
{
    public static async Task<BluetoothAdapterInfo> InspectAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            string? radioName = null;
            bool? radioEnabled = null;
            try
            {
                var radios = await Radio.GetRadiosAsync();
                foreach (var radio in radios)
                {
                    if (radio.Kind != RadioKind.Bluetooth) continue;
                    radioName = radio.Name;
                    radioEnabled = radio.State == RadioState.On;
                    break;
                }
            }
            catch
            {
                // Radio API 在部分受限环境不可用（例如缺少 radios capability），不影响适配器探测。
            }

            BluetoothAdapter? adapter = null;
            try
            {
                adapter = await BluetoothAdapter.GetDefaultAsync();
            }
            catch (Exception ex)
            {
                return new BluetoothAdapterInfo(false, false, false, false, radioName, $"{ex.GetType().Name}: {ex.Message}");
            }

            if (adapter is null)
            {
                return new BluetoothAdapterInfo(
                    false,
                    false,
                    false,
                    false,
                    radioName,
                    "BluetoothAdapter.GetDefaultAsync() 返回 null");
            }

            // BluetoothAdapter 本身没有 IsEnabled；开关状态从 Radio 读取（Radio.GetRadiosAsync 或 adapter.GetRadioAsync）。
            if (radioEnabled is null)
            {
                try
                {
                    var radio = await adapter.GetRadioAsync();
                    if (radio is not null)
                    {
                        radioName ??= radio.Name;
                        radioEnabled = radio.State == RadioState.On;
                    }
                }
                catch
                {
                }
            }

            var isEnabled = radioEnabled ?? false;
            return new BluetoothAdapterInfo(
                HasAdapter: true,
                IsEnabled: isEnabled,
                IsLowEnergySupported: adapter.IsLowEnergySupported,
                IsClassicSupported: adapter.IsClassicSupported,
                RadioName: radioName,
                Error: null,
                IsEnabledKnown: radioEnabled.HasValue);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new BluetoothAdapterInfo(false, false, false, false, null, $"{ex.GetType().Name}: {ex.Message}");
        }
    }
}
