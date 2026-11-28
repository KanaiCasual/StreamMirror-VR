// StreamMirror VR - core: settings.
//
// The same file and the same "something changed" signal the settings app already uses, so the app drives 2.0 as it
// is: the file is read once at start and again only when the app bumps its counter in shared memory - compared once
// per frame, a memory read. Every key of 1.x means the same thing here.
#pragma once

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <cstdint>
#include <string>
#include <utility>
#include <vector>

#include "gaze_grid.h"
#include "log.h"

namespace stream_mirror {

    enum class Style { Ring = 0, Glow = 1, Dot = 2, Spotlight = 3, Bubble = 4, Solid = 5, Heatmap = 6, Ghost = 7 };

    struct Settings {
        // Ring.
        bool enabled = true;
        Style style = Style::Ghost;
        bool screenBlend = true;
        float solidity = 0.4f;
        float radius = 0.042f; // Sizes: fractions of the (uncropped) eye image height.
        float thickness = 0.0010f;
        float feather = 0.0010f;
        float color[3] = {40 / 255.f, 170 / 255.f, 245 / 255.f};
        float opacity = 0.5f;
        float fillOpacity = 0.f;
        float glowWidth = 0.0028f;
        float glowStrength = 0.4f;
        float tailOpacity = 0.7f;
        float tailMax = 0.2f;
        float trailMs = 200.f;
        float blobTrailMs = 450.f;
        float heatMs = 2000.f;
        float heatCoolMs = 700.f;
        bool worldAnchored = true;
        float shadowOpacity = 0.3f;
        // Motion.
        bool adaptiveFilter = true;
        float filterMinCutoff = 1.5f;
        float filterBeta = 8.f;
        float smoothingMs = 60.f;
        float holdMs = 300.f;
        float fadeMs = 150.f;
        float dwellMs = 500.f;
        float dwellShrink = 0.25f;
        // Placement.
        float focusDistance = 0.f; // Metres; 0 = far away.
        float offsetX = 0.f;       // Trim, fractions of the image height (+X right, +Y up).
        float offsetY = 0.f;
        bool headsetMarker = false;
        // A faint circle in the headset where the eyes look, for the streamer alone: never in the stream.
        bool headsetGazeCircle = false;
        float headsetGazeCircleStrength = 0.2f; // Its opacity, 0..1.
        float headsetGazeCircleSize = 1.f;      // Its radius, in rings: 1 = the stream's ring.
        bool headsetGazeCircleFocus = true;     // It tightens with the stream's ring during a dwell.
        // Crop.
        bool cropEnabled = false;
        float cropAspect = 16.f / 9.f; // 0 = free (cropWidth counts).
        float cropCenterX = 0.5f;
        float cropCenterY = 0.5f;
        float cropHeight = 0.5f;
        float cropWidth = 1.f;
        bool cropFollowVertical = false;
        float cropFollowDeadzone = 0.4f;
        float cropFollowReach = 1.f;
        float cropFollowGlideMs = 500.f;
        bool cropFollowReturn = true;
        float cropFollowHomeMs = 1200.f;
        bool stabilize = false;
        float stabilizeMinCutoff = 1.f;
        float stabilizeBeta = 8.f;
        float stabilizeRoom = 0.02f;
        bool stabilizeRoll = true;  // stabilize_roll: the steadying takes a sideways tilt of the head out too (the box turns).
        // stabilize_tilt=head|smooth|level, ahead of stabilize_roll when set: the tilt follows the head, is smoothed by the
        // steadying (stabilize_roll), or is locked level - the box turns against the head's whole tilt against the world's
        // up, steadying on or off, as far as the eye image lets it.
        bool levelHorizon = false;
        std::string stabilizeTilt;
        // picture_source=steamvr|game: an OpenXR game that runs through SteamVR is mirrored from SteamVR's compositor by the
        // helper (steamvr, the default: SteamVR's overlays are in the picture) or from inside the game by the mirror layer
        // (game: the game's own picture, no overlay). Per crop profile.
        bool pictureFromGame = false;
        // show_panels: the OpenXR mirror lays other tools' flat panels (quad layers, such as OpenKneeboard's kneeboards)
        // over the picture, where the headset shows them. On unless turned off.
        bool showPanels = true;
        // New in 2.0.
        int eye = 1;                // mirror_eye=left|right. The right eye unless told otherwise.
        uint32_t outputMaxSide = 3840; // output_max_side: the picture fits this by its 16:9 height, turned the box's way (0 = no limit).
        float outputFps = 0.f;      // output_fps: 0 = every frame the game makes.
        // output_ring_only: the readers get the ring alone on a see-through picture (premultiplied alpha), no game picture -
        // for a layer over a capture of the game's window on the monitor.
        bool outputRingOnly = false;
        // The desktop ring (desktop-ring.ini, see DesktopRingFilePath): where the game's own desktop window lies in the
        // eye image, as the app's alignment found it - the game's own section, else [default]. With the ring alone this
        // box is the picture, fixed: no follow, steadying or tilt, as the game's window has none. Not valid = the crop box.
        struct DesktopBox {
            bool valid = false;
            int eye = 1;                         // eye=left|right: the eye the game's window shows.
            float centerX = 0.5f, centerY = 0.5f; // center_x/center_y: fractions of the eye image.
            float height = 1.f;                  // height: a fraction of the eye image's height.
            float aspect = 16.f / 9.f;           // aspect: the window's width / height.
            std::string section;                 // Where it came from: the game's name or "default".
            bool ringOnly = false;               // ring_only=1, in a game's own section: the ring alone whenever that game
                                                 // runs, whatever output_ring_only says.
        };
        DesktopBox desktopBox;
        // The eye the picture is made from - the one every producer must hand over: the desktop window's while the ring
        // is alone and lined up with it, else mirror_eye.
        int mirroredEye() const {
            return outputRingOnly && desktopBox.valid ? (desktopBox.eye == 0 ? 0 : 1) : eye == 0 ? 0 : 1;
        }
        int gazeSource = 0;         // gaze_source=auto|headset|vrchat|sranibro|fixed: 0 headset, else SRanibro raw, else VRChat; 1/2/3 that
                                    // one only; 4 a fixed centre (headsets without eye tracking).
        int rawGazePort = 9006;     // raw_gaze_port: the gaze input port, where the helper listens for raw gaze (any sender).
        // gaze_source=fixed: the ring sits where straight ahead lands in each eye - the spot Quad-Views-Foveated puts its
        // sharp area at when it has no eye tracking - and is drawn the size of that area. fixed_focus_width/height: the
        // area as fractions of the eye image (the app copies Quad-Views-Foveated's fixed sections; 0 = none known, the
        // ring keeps its own radius). fixed_focus_offset_x/y: that layer's fixed offsets, in its -1..1 units (x is
        // mirrored for the left eye, as it does).
        float fixedFocusWidth = 0.f, fixedFocusHeight = 0.f;
        float fixedFocusOffsetX = 0.f, fixedFocusOffsetY = 0.f;
        float vrchatScale = 1.6f;   // vrchat_scale: multiplies the avatar's sideways gaze before it becomes a direction (setups differ).
        float vrchatScaleUp = 1.6f;   // vrchat_scale_up: the same for looking up...
        float vrchatScaleDown = 1.6f; // vrchat_scale_down: ...and down (trackers under the eye read the two very differently).
        int vrchatCalibrate = 0;      // vrchat_calibrate=1: the app asks the helper to run the quick in-headset calibration once; 2 the thorough one.
        // vrchat_map_x / vrchat_map_y: "value:tangent,..." from that calibration, sorted by value. With two or more
        // points on each axis these replace the scales: value -> tangent of the angle, straight lines between points.
        std::vector<std::pair<float, float>> vrchatMapX, vrchatMapY;
        // vrchat_map_corners: "tx,ty,gainX,gainY;..." for the four quadrants (+x+y, -x+y, +x-y, -x-y) from the diagonal
        // targets: at the corner (tx, ty) the axis maps alone came out short or long by these factors. Empty = no correction.
        struct CornerGain {
            float tx, ty, gainX, gainY;
        };
        std::vector<CornerGain> vrchatCorners;
        std::string vrchatCalibrated; // vrchat_calibrated: what the last calibration left ("running ..." while it goes).
        // vrchat_map_grid: the thorough calibration's map (gaze_grid.h) - taken ahead of the axis maps when it is there.
        grid::Grid vrchatGrid;
        std::string vrchatCalibrationInfo; // vrchat_calibration_info: what the last calibration measured, for the app.
    };

    class SettingsSource {
      public:
        ~SettingsSource();

        // Reads the file now and connects to the app's signal.
        void open();

        // The game this producer runs for; a crop profile made for it (crop-profiles.ini, see below) then overrides the
        // crop keys of the file, now and at every reload - unless the file names it as the profile open in the app
        // (open_crop_profile=<name>): the app keeps that profile's framing in the file, so the file wins. Empty = no
        // profile.
        void setGame(const char* program, const char* application);
        const std::string& activeProfile() const {
            return _activeProfile;
        }

        // Once per frame. True when the settings were read again.
        bool refreshIfSignalled();

        const Settings& get() const {
            return _settings;
        }
        Settings& mutableSettings() {
            return _settings;
        }

        // Writes these keys back into the file, leaving every other line exactly as it is (the calibration nudge).
        void persist(const std::vector<std::pair<std::string, std::string>>& values);

        // The app's block: also carries the crop tool's picture request and the capture key.
        struct Signal {
            uint32_t magic;
            uint32_t version;
            volatile LONG generation;
            volatile LONG snapshotRequest;
            volatile LONG captureKey;
            volatile LONG countdown; // Seconds left on the app's capture countdown (0 = none): shown large in the headset.
            // The app's visible-edge finder: 0 off, else the bar being set (1 left, 2 right, 3 top, 4 bottom), and where
            // the four bars are, as fractions of the mirrored eye's image. The producer draws them in the headset.
            volatile LONG edgeTool;
            float edgeLeft, edgeRight, edgeTop, edgeBottom;
            // The desktop cover's hotkey, as the app wants it watched: the virtual-key code in the low byte, and above it
            // which of Alt (0x100), Ctrl (0x200), Shift (0x400) and the Windows key (0x800) go with it - exactly those,
            // no others. A modifier names its key with the same bit four places up for the left key (0x1000 to
            // 0x8000) and eight places up for the right one (0x10000 to 0x80000): one of them = that key and not the
            // other, both = both keys together, neither = either key.
            // 0 = none (and 0 whenever the app is not running). The cover is the app's; only the key is seen here.
            volatile LONG coverKey;
        };
        Signal* signal() const {
            return _signal;
        }

      private:
        void read();

        void applyProfile(Settings& settings);
        void applyDesktopRing(Settings& settings) const;
        static void ApplyKey(Settings& settings, const std::string& key, const std::string& value);

        Settings _settings;
        std::string _program, _application, _activeProfile, _openProfile;
        HANDLE _mapping = nullptr;
        Signal* _signal = nullptr;
        LONG _seenGeneration = 0;
    };

    std::wstring SettingsFilePath();
    // %LocalAppData%\StreamMirror\crop-profiles.ini: "[name]" sections with "game=<program or application>"
    // and any crop_* / stabilize* keys, written by the settings app.
    std::wstring ProfilesFilePath();
    // %LocalAppData%\StreamMirror\desktop-ring.ini: "[<program or application>]" sections and a "[default]" one, each
    // with eye, center_x, center_y, height and aspect - written by the settings app's Desktop ring page.
    std::wstring DesktopRingFilePath();

} // namespace stream_mirror
