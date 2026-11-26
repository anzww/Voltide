using System;
using System.Collections.Generic;
using Voltide.Core;
using Voltide.Interop;

namespace Voltide.Providers
{
    /// <summary>
    /// Generic Bluetooth Low Energy mouse, keyboard and other peripheral support.
    ///
    /// Battery Level (0x2A19) lives in the standard Battery Service (0x180F).
    /// Windows already pair-manages these devices, so no vendor driver is needed:
    /// the reading comes from the same GATT battery the setup app shows.
    ///
    /// BLE-only, like other BLE clients: a classic-Bluetooth mouse without a
    /// Battery Service cannot be read through this path. A device that is
    /// connected as USB or 2.4G also remains handled by its existing provider.
    /// </summary>
    public class BluetoothBatteryProvider : IDeviceProvider
    {
        public string Name { get { return "Bluetooth Battery"; } }

        public List<DeviceInfo> Discover(List<HidDeviceInfo> catalog)
        {
            List<DeviceInfo> found = new List<DeviceInfo>();
            foreach (BluetoothDeviceInfo bt in BluetoothNative.Enumerate())
            {
                DeviceInfo d = new DeviceInfo();
                d.Id = "ble-" + bt.Address;
                d.Brand = "Bluetooth";
                d.Model = bt.Name;
                d.ShortModel = bt.Name;
                d.Name = bt.Name;
                d.Kind = DeviceKind.Other;
                d.HidPath = bt.ServicePath;
                d.ProviderName = Name;
                d.ReceiverId = bt.Address;
                found.Add(d);
            }
            return found;
        }

        public DeviceReading Read(DeviceInfo device)
        {
            DeviceReading reading = new DeviceReading();
            reading.UpdatedAt = DateTime.Now;
            reading.Level = BatteryLevel.Unknown;
            reading.Detail = "蓝牙";

            try
            {
                BluetoothDeviceInfo bt = BluetoothNative.Find(device == null
                    ? null : device.ReceiverId);
                if (bt == null)
                {
                    reading.Sleeping = true;
                    reading.Error = "蓝牙设备当前不可用";
                    return reading;
                }

                int? percent = BluetoothNative.ReadBatteryLevel(bt);
                if (!percent.HasValue)
                {
                    // A connected BLE device may not expose a readable battery
                    // value or may be asleep. Keeping the card as asleep lets the
                    // UI retain its last verified reading instead of showing 0%.
                    reading.Sleeping = true;
                    reading.Error = "蓝牙电量暂不可读";
                    return reading;
                }

                reading.Percent = percent.Value;
                reading.Level = BatteryMath.FromPercent(percent.Value);
                reading.ChargingKnown = false;
                reading.Online = true;
                return reading;
            }
            catch (Exception ex)
            {
                reading.Error = ex.Message;
                return reading;
            }
        }
    }
}
