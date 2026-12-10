#pragma once
#include <string>
#include <vector>

enum class DeviceKind { Other, Mouse, Headset, Keyboard, Gamepad, Phone };

// One battery-powered device, as seen during a single poll.
struct DeviceStatus {
    std::wstring key;          // stable identity across polls (used for the tray icon id)
    std::wstring name;         // human readable name
    std::wstring via;          // "2.4 GHz receiver", "Bluetooth", "USB cable", ...
    DeviceKind kind = DeviceKind::Other;
    int  percent    = -1;      // 0..100, or -1 when unknown right now
    std::wstring detail;       // extra breakdown for the tooltip, e.g. "L 80%, R 75%, case 40%"
    std::wstring levelText;    // set when the device only reports coarse levels ("Low", "Full"...)
    bool charging   = false;
    bool asleep     = false;   // receiver answered but the device is sleeping (keep last value)
    bool connected  = true;    // false: receiver present, device switched off (hidden)
    int  millivolts = 0;       // battery voltage when reported (0 = unknown)
    int  graceSec   = 0;       // keep showing the last value this long if the device stops answering
    unsigned short vid = 0, pid = 0;  // USB ids of the receiver / cable (0 = not a USB HID device)
    std::wstring source;       // where the level comes from ("HID battery usage", "Windows Bluetooth", ...; empty = vendor driver)
};

// A driver's explanation of what it found (or why it found no battery), for the Manager's device
// details and diagnostics export. Never contains device paths or serial numbers.
struct DeviceNote {
    unsigned short vid = 0, pid = 0;
    std::wstring device;
    std::wstring message;
};

// Notes from the most recent PollAllDevices() (thread-safe copy).
std::vector<DeviceNote> LastPollNotes();

// Queries every supported device. Blocking (can take a second or two); call from a worker thread.
std::vector<DeviceStatus> PollAllDevices();

// Prints every HID collection (for adding support for new devices).
std::wstring DumpHidCollections();

// A connected HID top-level collection, including devices that do not expose battery data.
// The path itself is deliberately not returned to the UI; key is a stable local hash.
struct HidDeviceInfo {
    std::wstring key;
    std::wstring productName;
    std::wstring manufacturerName;
    unsigned short vid = 0, pid = 0;
    int iface = -1;
    unsigned short usagePage = 0, usage = 0;
    unsigned short inputLength = 0, outputLength = 0, featureLength = 0;
    bool bluetooth = false;  // the HID device is on the Bluetooth stack (it may come and go while it sleeps)
};

std::vector<HidDeviceInfo> EnumerateHidDevices();
