using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Voltide.Interop
{
    /// <summary>A paired Bluetooth LE peripheral and its Battery Service.</summary>
    public class BluetoothDeviceInfo
    {
        public string Address;
        public string Name;
        public string ServicePath;
        public string DevicePath;
    }

    /// <summary>
    /// Reads Battery Level (0x2A19) from the standard Bluetooth Battery Service
    /// (0x180F) through Windows' native GATT API.
    ///
    /// This avoids WinRT projections and third-party BLE libraries, which keeps
    /// the app compatible with its .NET Framework 4.8 desktop build. The native
    /// API reports only devices Windows already manages; it never initiates a
    /// pairing prompt.
    /// </summary>
    public static class BluetoothNative
    {
        private const uint GattFlagNone = 0;
        private const uint GattFlagReadFromDevice = 0x00000004;
        private const uint ErrorMoreData = 0x800700EA;

        private static readonly Guid BatteryService =
            new Guid("0000180f-0000-1000-8000-00805f9b34fb");
        private static readonly Guid BatteryLevel =
            new Guid("00002a19-0000-1000-8000-00805f9b34fb");
        private static readonly Guid GattServiceInterface =
            new Guid("6e3bb679-4372-40c8-9eaa-4509df260cd8");
        private static readonly Guid BluetoothLeDeviceInterface =
            new Guid("781aee18-7733-4ce4-add0-91f41c67b592");

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(
            ref Guid classGuid, IntPtr enumerator, IntPtr parent, uint flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(
            IntPtr set, IntPtr deviceInfo, ref Guid interfaceClass, uint index,
            ref SP_DEVICE_INTERFACE_DATA data);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(
            IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail,
            uint detailSize, out uint required, IntPtr deviceInfo);

        [DllImport("setupapi.dll")]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFile(
            string fileName, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("BluetoothApis.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern uint BluetoothGATTGetCharacteristics(
            IntPtr service, IntPtr ignored, ushort count, IntPtr buffer,
            out ushort actual, uint flags);

        [DllImport("BluetoothApis.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern uint BluetoothGATTGetCharacteristicValue(
            IntPtr service, ref BthLeGattCharacteristic characteristic, uint size,
            IntPtr value, out ushort required, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public int Size;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Explicit, Size = 20)]
        private struct BthLeUuid
        {
            [FieldOffset(0)] [MarshalAs(UnmanagedType.I1)] public bool IsShortUuid;
            [FieldOffset(4)] public ushort ShortUuid;
            [FieldOffset(4)] public Guid LongUuid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BthLeGattCharacteristic
        {
            public ushort ServiceHandle;
            public BthLeUuid Uuid;
            public ushort AttributeHandle;
            public ushort CharacteristicValueHandle;
            [MarshalAs(UnmanagedType.I1)] public bool IsBroadcastable;
            [MarshalAs(UnmanagedType.I1)] public bool IsReadable;
            [MarshalAs(UnmanagedType.I1)] public bool IsWritable;
            [MarshalAs(UnmanagedType.I1)] public bool IsWritableWithoutResponse;
            [MarshalAs(UnmanagedType.I1)] public bool IsSignedWritable;
            [MarshalAs(UnmanagedType.I1)] public bool IsNotifiable;
            [MarshalAs(UnmanagedType.I1)] public bool IsIndicatable;
            [MarshalAs(UnmanagedType.I1)] public bool HasExtendedProperties;
        }

        public static List<BluetoothDeviceInfo> Enumerate()
        {
            List<BluetoothDeviceInfo> result = new List<BluetoothDeviceInfo>();
            List<string> devicePaths = EnumerateInterfacePaths(BluetoothLeDeviceInterface);
            List<string> servicePaths = EnumerateInterfacePaths(GattServiceInterface);
            string batteryMarker = "{" + BatteryService.ToString("D") + "}";
            servicePaths.RemoveAll(delegate(string path)
            {
                return path.IndexOf(batteryMarker,
                    StringComparison.OrdinalIgnoreCase) < 0;
            });

            using (RegistryKey root = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Enum\BTHLE"))
            {
                if (root == null) return result;
                foreach (string addressLeaf in root.GetSubKeyNames())
                {
                    string address = ParseAddress(addressLeaf);
                    if (address == null) continue;

                    using (RegistryKey addressKey = root.OpenSubKey(addressLeaf))
                    {
                        if (addressKey == null) continue;
                        foreach (string instanceLeaf in addressKey.GetSubKeyNames())
                        {
                            using (RegistryKey instanceKey =
                                addressKey.OpenSubKey(instanceLeaf))
                            {
                                if (instanceKey == null) continue;
                                string name = instanceKey.GetValue("FriendlyName") as string;
                                string prefix = null;
                                using (RegistryKey parameters =
                                    instanceKey.OpenSubKey("Device Parameters"))
                                {
                                    if (parameters != null)
                                        prefix = parameters.GetValue("ParentIdPrefix") as string;
                                }

                                string devicePath = FindPath(devicePaths, address, prefix);
                                string servicePath = FindPath(servicePaths, address, prefix);
                                if (devicePath == null || servicePath == null) continue;

                                BluetoothDeviceInfo info = new BluetoothDeviceInfo();
                                info.Address = address;
                                info.Name = string.IsNullOrEmpty(name)
                                    ? "Bluetooth LE" : name;
                                info.ServicePath = servicePath;
                                info.DevicePath = devicePath;
                                result.Add(info);
                            }
                        }
                    }
                }
            }
            return result;
        }

        /// <summary>Find the current GATT endpoint for a previously discovered address.</summary>
        public static BluetoothDeviceInfo Find(string address)
        {
            if (string.IsNullOrEmpty(address)) return null;
            foreach (BluetoothDeviceInfo device in Enumerate())
            {
                if (string.Equals(device.Address, address,
                    StringComparison.OrdinalIgnoreCase))
                    return device;
            }
            return null;
        }

        /// <summary>Reads Battery Level (0x2A19), or null when unavailable.</summary>
        public static int? ReadBatteryLevel(BluetoothDeviceInfo device)
        {
            if (device == null || string.IsNullOrEmpty(device.ServicePath)) return null;

            IntPtr handle = CreateFile(device.ServicePath, 0x80000000u, 3u, IntPtr.Zero, 3u, 0,
                IntPtr.Zero);
            if (handle == new IntPtr(-1))
            {
                return null;
            }

            try
            {
                ushort count;
                uint result = BluetoothGATTGetCharacteristics(handle, IntPtr.Zero, 0,
                    IntPtr.Zero, out count, GattFlagNone);
                if (!SizeQuerySucceeded(result) || count == 0)
                {
                    return null;
                }

                int itemSize = Marshal.SizeOf(typeof(BthLeGattCharacteristic));
                IntPtr buffer = Marshal.AllocHGlobal(itemSize * count);
                try
                {
                    ushort actual;
                    result = BluetoothGATTGetCharacteristics(handle, IntPtr.Zero, count,
                        buffer, out actual, GattFlagNone);
                    if (result != 0)
                    {
                        return null;
                    }

                    for (int i = 0; i < actual; i++)
                    {
                        BthLeGattCharacteristic characteristic =
                            (BthLeGattCharacteristic)Marshal.PtrToStructure(
                                IntPtr.Add(buffer, i * itemSize),
                                typeof(BthLeGattCharacteristic));
                        if (!UuidMatches(characteristic.Uuid, BatteryLevel))
                            continue;
                        return ReadValue(handle, ref characteristic);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            finally
            {
                CloseHandle(handle);
            }
            return null;
        }

        private static int? ReadValue(IntPtr handle,
            ref BthLeGattCharacteristic characteristic)
        {
            // BTH_LE_GATT_CHARACTERISTIC_VALUE: ULONG DataSize; UCHAR Data[1].
            // The native call needs a 16-byte scratch buffer for the structure.
            IntPtr value = Marshal.AllocHGlobal(16);
            try
            {
                ushort required;
                uint result = BluetoothGATTGetCharacteristicValue(handle,
                    ref characteristic, 16, value, out required,
                    GattFlagReadFromDevice);
                if (result != 0)
                {
                    result = BluetoothGATTGetCharacteristicValue(handle,
                        ref characteristic, 16, value, out required,
                        GattFlagNone);
                }
                if (result != 0)
                    return null;

                int dataSize = Marshal.ReadInt32(value, 0);
                if (dataSize < 1 || dataSize > 8) return null;
                // Battery Level is a single UINT8. Reading the last byte keeps
                // the same value for a 1-byte field while avoiding alignment
                // assumptions about the trailing UCHAR array.
                int percent = Marshal.ReadByte(value, 4 + dataSize - 1);
                return percent >= 0 && percent <= 100 ? percent : (int?)null;
            }
            finally
            {
                Marshal.FreeHGlobal(value);
            }
        }

        private static List<string> EnumerateInterfacePaths(Guid interfaceGuid)
        {
            List<string> paths = new List<string>();
            IntPtr set = SetupDiGetClassDevs(ref interfaceGuid, IntPtr.Zero,
                IntPtr.Zero, 0x12);
            if (set == new IntPtr(-1)) return paths;
            try
            {
                SP_DEVICE_INTERFACE_DATA data = new SP_DEVICE_INTERFACE_DATA();
                data.Size = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                for (uint index = 0; ; index++)
                {
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref interfaceGuid,
                        index, ref data)) break;

                    uint required;
                    SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero,
                        0, out required, IntPtr.Zero);
                    if (required == 0) continue;

                    IntPtr detail = Marshal.AllocHGlobal((int)required);
                    try
                    {
                        Marshal.WriteInt32(detail, 0, IntPtr.Size == 8 ? 8 : 6);
                        uint actual;
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref data, detail,
                            required, out actual, IntPtr.Zero))
                            continue;
                        string path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4));
                        if (!string.IsNullOrEmpty(path)) paths.Add(path);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detail);
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(set);
            }
            return paths;
        }

        private static string FindPath(List<string> paths, string address, string prefix)
        {
            foreach (string path in paths)
            {
                if (path.IndexOf(address, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (string.IsNullOrEmpty(prefix) ||
                    path.IndexOf(prefix, StringComparison.OrdinalIgnoreCase) >= 0)
                    return path;
            }
            return null;
        }

        private static string ParseAddress(string keyName)
        {
            if (!keyName.StartsWith("DEV_", StringComparison.OrdinalIgnoreCase))
                return null;
            string address = keyName.Substring(4);
            return address.Length == 12 ? address.ToUpperInvariant() : null;
        }

        private static bool UuidMatches(BthLeUuid uuid, Guid expected)
        {
            if (uuid.IsShortUuid)
                return uuid.ShortUuid == BitConverter.ToUInt16(expected.ToByteArray(), 0);
            return uuid.LongUuid == expected;
        }

        private static bool SizeQuerySucceeded(uint result)
        {
            // GATT's count query returns ERROR_MORE_DATA after filling the count.
            // The second call with the allocated buffer returns S_OK.
            return result == 0 || result == ErrorMoreData;
        }
    }
}
