// StreamMirror VR - the OpenVR helper: what the headset shows for the settings app in SteamVR games.
//
// The OpenXR layer draws these into a layer of its own over the game's. This program has no hand in a SteamVR game's
// images, so it shows them as OpenVR overlays instead. The calibration marker: the corner-bracket reticle in the ring's
// colour, head-locked, two metres out along the line from the recorded eye through where the stream's ring is - only
// while headset_marker=1 in the settings file, which only the settings app sets. The gaze circle (headset_gaze_circle=1):
// SteamVR's mirror, which the stream is taken from, has every overlay in it, so the circle is shown to the OTHER eye only.
#pragma once

#include <d3d11.h>
#include <openvr.h>
#include <wrl/client.h>

#include "../core/pipeline.h"

namespace stream_mirror {

    class HeadsetMarker {
      public:
        ~HeadsetMarker();

        // Shows the marker where `output` says the ring is for the recorded `eye`, or hides it when there is none.
        void update(const FrameOutput& output, const FrameInput& input, int eye);
        // Shows the faint gaze circle to the eye the stream is NOT taken from (`eye` is the recorded one), where that eye
        // looks; hidden while `otherEyeRead` (a capture takes that eye's picture too) or when the circle is off.
        void updateCircle(const FrameOutput& output, const FrameInput& input, int eye, bool otherEyeRead);
        // Shows the capture countdown (seconds, 0 = none) straight ahead, two metres out.
        void updateCountdown(int seconds);
        // Shows the edge finder's bars over the mirrored eye's view (a side-by-side overlay: the other eye sees nothing).
        // The textures live on `device` and are updated in place: a new texture at each change made the whole overlay blink.
        void updateEdges(const FrameOutput& output, const FrameInput& input, ID3D11Device* device);
        void hide(); // Everything: the marker, the gaze circle, the countdown, the edge bars.
        void hideMarker();
        void hideCircle();

      private:
        bool ensure(const float color[3]);

        vr::VROverlayHandle_t _handle = vr::k_ulOverlayHandleInvalid;
        bool _shown = false;
        vr::VROverlayHandle_t _circle = vr::k_ulOverlayHandleInvalid;
        bool _circleShown = false;
        int _circleEye = -1; // Whose half of the side-by-side texture holds the circle; -1 = none uploaded yet.
        float _circleLine = 0.f; // The line width it was drawn with.
        vr::VROverlayHandle_t _countdown = vr::k_ulOverlayHandleInvalid;
        int _countdownShown = 0;
        vr::VROverlayHandle_t _edges = vr::k_ulOverlayHandleInvalid;       // The black base with the grey blocks.
        vr::VROverlayHandle_t _edgesActive = vr::k_ulOverlayHandleInvalid; // The white block of the edge being set; its alpha flashes.
        Microsoft::WRL::ComPtr<ID3D11Texture2D> _edgesTexture[2]; // The base's and the active block's, side by side.
        bool _edgesShown = false;
        int _edgesBar = 0, _edgesEye = -1, _edgesHeight = 0;
        float _edgesValues[4] = {};
        float _color[3] = {-1.f, -1.f, -1.f};
        int _logProblem = 0;
    };

} // namespace stream_mirror
