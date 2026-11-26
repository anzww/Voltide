using System;
using System.Collections.Generic;
using System.Text;
using Voltide.Core;
using Voltide.Interop;

namespace Voltide.Providers
{
    /// <summary>
    /// MCHOSE (迈丛) AX5 Pro / AX5 Pro Max 2.4G wireless mouse.
    ///
    /// The stock A5/AX5 driver identifies the wireless receiver as
    /// VID_2023&amp;PID_F024. The xvi_models table in the official 2.0.6.6
    /// package maps F024 to AX5 Pro / AX5 Pro Max. The device description
    /// exposed by Windows is the useful model discriminator: "MCHOSE AX5 2.4G".
    ///
    /// Battery code is taken from the signed DriverCore.exe's GetBattery:
    ///
    ///     request[3] = 0x02       // protocol/device route
    ///     request[4] = 0x02       // payload length
    ///     request[6] = 0x83       // GET battery
    ///
    /// It is sent as a 65-byte HID SET_FEATURE report. The reply is fetched with
    /// GET_FEATURE and exposes:
    ///
    ///     reply[3] = 0x02
    ///     reply[6] = 0x83
    ///     reply[7] = charging status (1 while charging)
    ///     reply[8] = battery percentage (0..100)
    ///
    /// The vendor driver uses a 30 ms wait. A slightly longer wait is used here
    /// because opening a fresh HID handle costs more than reusing a vendor one.
    /// </summary>
    public class MchoseAx5MouseProvider : IDeviceProvider
    {
        private const ushort MchoseVid = 0x2023;
        private const ushort Ax5ProWirelessPid = 0xF024;
        private const int FeatureLength = 65;
        private const byte ReportRoute = 0x02;
        private const byte CmdBattery = 0x83;
        private const int ChargingIndex = 7;
        private const int BatteryIndex = 8;
        private const int ResponseDelayMs = 60;

        public string Name { get { return "MCHOSE AX5"; } }

        public List<DeviceInfo> Discover(List<HidDeviceInfo> catalog)
        {
            List<DeviceInfo> found = new List<DeviceInfo>();
            if (catalog == null) return found;

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (HidDeviceInfo h in catalog)
            {
                if (!MatchesReceiver(h)) continue;
                if (!seen.Add(h.Path)) continue;

                DeviceInfo d = new DeviceInfo();
                d.Id = "mchoseax5-" + h.VendorId.ToString("X4") + ":" + h.ProductId.ToString("X4");
                d.Brand = "MCHOSE";
                d.Model = ModelFromName(h.ProductName);
                d.ShortModel = d.Model;
                d.Name = "MCHOSE " + d.Model;
                d.Kind = DeviceKind.Mouse;
                d.VendorId = h.VendorId;
                d.ProductId = h.ProductId;
                d.HidPath = h.Path;
                d.ProviderName = Name;
                found.Add(d);
            }
            return found;
        }

        public DeviceReading Read(DeviceInfo device)
        {
            DeviceReading reading = new DeviceReading();
            reading.UpdatedAt = DateTime.Now;
            reading.Level = BatteryLevel.Unknown;

            if (device == null || device.VendorId != MchoseVid ||
                device.ProductId != Ax5ProWirelessPid ||
                string.IsNullOrEmpty(device.HidPath))
            {
                reading.Error = "不支持的 MCHOSE AX5 接收器";
                return reading;
            }

            try
            {
                using (HidSession session = new HidSession(device.HidPath, FeatureLength, FeatureLength))
                {
                    byte[] query = CreateBatteryQuery();
                    if (!HidNative.HidD_SetFeature(session.Handle, query, query.Length))
                    {
                        reading.Error = "发送电量查询失败";
                        return reading;
                    }

                    // The answer arrives in the firmware's Feature bank. Reading
                    // once immediately can return the previous bank, so retry and
                    // require the command byte to match 0x83.
                    for (int attempt = 0; attempt < 5; attempt++)
                    {
                        System.Threading.Thread.Sleep(attempt == 0 ? ResponseDelayMs : 35);

                        byte[] reply = new byte[FeatureLength];
                        reply[3] = ReportRoute;
                        if (!HidNative.HidD_GetFeature(session.Handle, reply, reply.Length)) continue;
                        if (reply[6] != CmdBattery) continue;

                        int charging = reply[ChargingIndex];
                        int percent = reply[BatteryIndex];
                        reading.Raw = ToHex(reply);
                        reading.Detail = charging == 1 ? "2.4G 充电中" : "2.4G";

                        if (percent <= 0 || percent > 100)
                        {
                            reading.Sleeping = true;
                            reading.Error = "鼠标休眠或未连接";
                            return reading;
                        }

                        reading.Percent = percent;
                        reading.Level = BatteryMath.FromPercent(percent);
                        reading.Charging = charging == 1;
                        reading.ChargingKnown = true;
                        reading.Online = true;
                        return reading;
                    }

                    reading.Sleeping = true;
                    reading.Error = "鼠标休眠或未响应";
                }
            }
            catch (Exception ex)
            {
                reading.Error = ex.Message;
            }

            return reading;
        }

        /// <summary>
        /// Exact GET_BATTERY frame used by the official A5/AX5 driver.
        /// This method is internal so the protocol can be checked without a
        /// receiver attached.
        /// </summary>
        internal static byte[] CreateBatteryQuery()
        {
            byte[] request = new byte[FeatureLength];
            request[3] = ReportRoute;
            request[4] = 2;
            request[6] = CmdBattery;
            return request;
        }

        /// <summary>
        /// Parses a vendor AX5 battery response. Values outside 0..100 and a
        /// mismatched command are rejected instead of being presented as data.
        /// </summary>
        internal static bool TryParseBattery(byte[] reply, out int percent, out bool charging)
        {
            percent = 0;
            charging = false;
            if (reply == null || reply.Length < BatteryIndex + 1) return false;
            if (reply[6] != CmdBattery) return false;

            int value = reply[BatteryIndex];
            if (value <= 0 || value > 100) return false;
            percent = value;
            charging = reply[ChargingIndex] == 1;
            return true;
        }

        private static bool MatchesReceiver(HidDeviceInfo hid)
        {
            if (hid == null || string.IsNullOrEmpty(hid.Path)) return false;
            if (hid.VendorId != MchoseVid || hid.ProductId != Ax5ProWirelessPid) return false;

            // The OEM driver selects the HID collection whose maximum Feature
            // report length is 65. Other collections on the same composite
            // receiver carry keyboard/mouse input and must not be queried.
            return hid.FeatureReportLength == FeatureLength;
        }

        private static string ModelFromName(string productName)
        {
            string name = (productName ?? "").Trim();
            if (name.StartsWith("MCHOSE", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(6).Trim();
            if (name.EndsWith("2.4G", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 4).Trim();
            if (name.Length > 0) return name;
            return "AX5";
        }

        private static string ToHex(byte[] bytes)
        {
            if (bytes == null) return "";
            StringBuilder text = new StringBuilder(bytes.Length * 3);
            for (int i = 0; i < bytes.Length; i++)
            {
                if (i != 0) text.Append(' ');
                text.Append(bytes[i].ToString("X2"));
            }
            return text.ToString();
        }
    }
}
