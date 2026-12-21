#pragma once

#include <cstdint>

namespace Rise::Native
{
    struct ArgbColor
    {
        uint8_t Alpha{};
        uint8_t Red{};
        uint8_t Green{};
        uint8_t Blue{};
    };

    struct OmbrePalette
    {
        ArgbColor TopStart;
        ArgbColor TopEnd;
        ArgbColor BottomStart;
        ArgbColor BottomEnd;
    };

    struct AcrylicPalette
    {
        ArgbColor Tint;
        ArgbColor Fallback;
        double TintOpacity{};
        double TintLuminosityOpacity{};
    };

    inline constexpr OmbrePalette GetOmbrePalette(bool lightTheme) noexcept
    {
        constexpr ArgbColor Transparent{ 0x00, 0x00, 0x00, 0x00 };
        constexpr ArgbColor TransparentWhite{ 0x00, 0xFF, 0xFF, 0xFF };
        return lightTheme
            ? OmbrePalette{ { 0xCC, 0xFF, 0xFF, 0xFF }, TransparentWhite, TransparentWhite, { 0xE6, 0xFF, 0xFF, 0xFF } }
            : OmbrePalette{ { 0x99, 0x00, 0x00, 0x00 }, Transparent, Transparent, { 0xB8, 0x00, 0x00, 0x00 } };
    }

    inline constexpr AcrylicPalette GetVisualiserPalette(bool lightTheme) noexcept
    {
        return lightTheme
            ? AcrylicPalette{ { 0xFF, 0xF5, 0xF5, 0xF5 }, { 0xB8, 0xF5, 0xF5, 0xF5 }, 0.50, 0.55 }
            : AcrylicPalette{ { 0xFF, 0x1A, 0x1A, 0x1A }, { 0xB3, 0x1A, 0x1A, 0x1A }, 0.40, 0.50 };
    }
}
