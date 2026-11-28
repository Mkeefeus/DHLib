#define WIN32_LEAN_AND_MEAN
#include "Overlay.h"

#include <windows.h>

#include <cmath>
#include <cstdlib>
#include <cstring>
#include <vector>

#include "Commands.h"
#include "EngineCalls.h"
#include "EngineLayout.h"
#include "Objects.h"
#include "Reflection.h"
#include "Values.h"

namespace dh::overlay {
namespace {

namespace L = dh::layout;

constexpr const char* DefaultFontPath = "EngineFonts.MediumFont";
constexpr float ReferenceScreenHeight = 1080.0f;
constexpr u8 BlendTranslucent = 2;

struct Color {
    u8 r = 255, g = 255, b = 255, a = 255;
};

struct Element {
    bool isText = false;
    bool isImage = false;
    float x = 0, y = 0, width = 0, height = 0, scale = 1;
    Color color;
    std::wstring text;
    UObject* font = nullptr;
    int fontIndex = -1;
    UObject* texture = nullptr;
    int textureIndex = -1;
    float u = 0, v = 0, uWidth = 1, vHeight = 1;  // in texels
};

// Where everything lives in Engine.Canvas and in its two draw functions. Read once through reflection.
struct CanvasLayout {
    bool ready = false;
    UObject* canvasClass = nullptr;
    int curX = -1, curY = -1, curZ = -1, clipX = -1, clipY = -1, drawColor = -1, font = -1, defaultTexture = -1;

    UObject* drawTile = nullptr;
    int tileTexture = -1, tileWidth = -1, tileHeight = -1, tileU = -1, tileV = -1, tileUL = -1, tileVL = -1;
    int tileColor = -1, tileClip = -1, tileBlend = -1;
    uint32_t tileClipMask = 0;

    UObject* drawText = nullptr;
    int textString = -1, textXScale = -1, textYScale = -1;
};

CanvasLayout g_layout;
std::vector<Element> g_elements;
std::vector<u8> g_parameters;
int g_localsOffset = -1;  // where the script frame keeps its parameters
uint64_t g_framesDrawn = 0;
float g_screenWidth = 0, g_screenHeight = 0;
bool g_faulted = false;
ULONGLONG g_lastFrameTick = 0;
ULONGLONG g_holdUntil = 0;
bool g_releaseControlsOnExpiry = false;
std::string g_lastError;

int OffsetOf(UObject* structure, const char* name) {
    UObject* property = reflection::FindProperty(structure, name);
    return property ? reflection::Describe(property).offset : -1;
}

bool ReadLayout() {
    CanvasLayout c;
    c.canvasClass = objects::Find("Engine.Canvas");
    if (!c.canvasClass) return false;
    c.curX = OffsetOf(c.canvasClass, "CurX");
    c.curY = OffsetOf(c.canvasClass, "CurY");
    c.curZ = OffsetOf(c.canvasClass, "CurZ");
    c.clipX = OffsetOf(c.canvasClass, "ClipX");
    c.clipY = OffsetOf(c.canvasClass, "ClipY");
    c.drawColor = OffsetOf(c.canvasClass, "DrawColor");
    c.font = OffsetOf(c.canvasClass, "Font");
    c.defaultTexture = OffsetOf(c.canvasClass, "DefaultTexture");

    c.drawTile = reflection::FindFunction(c.canvasClass, "DrawTile");
    c.drawText = reflection::FindFunction(c.canvasClass, "DrawText");
    if (!c.drawTile || !c.drawText) return false;

    c.tileTexture = OffsetOf(c.drawTile, "Tex");
    c.tileWidth = OffsetOf(c.drawTile, "XL");
    c.tileHeight = OffsetOf(c.drawTile, "YL");
    c.tileU = OffsetOf(c.drawTile, "U");
    c.tileV = OffsetOf(c.drawTile, "V");
    c.tileUL = OffsetOf(c.drawTile, "UL");
    c.tileVL = OffsetOf(c.drawTile, "VL");
    c.tileColor = OffsetOf(c.drawTile, "LColor");
    c.tileBlend = OffsetOf(c.drawTile, "Blend");
    UObject* clip = reflection::FindProperty(c.drawTile, "ClipTile");
    if (clip) {
        auto info = reflection::Describe(clip);
        c.tileClip = info.offset;
        c.tileClipMask = static_cast<uint32_t>(reinterpret_cast<uintptr_t>(info.extra));
    }

    c.textString = OffsetOf(c.drawText, "Text");
    c.textXScale = OffsetOf(c.drawText, "XScale");
    c.textYScale = OffsetOf(c.drawText, "YScale");

    for (int offset : { c.curX, c.curY, c.curZ, c.clipX, c.clipY, c.drawColor, c.font, c.defaultTexture, c.tileTexture, c.tileWidth,
                        c.tileHeight, c.tileU, c.tileV, c.tileUL, c.tileVL, c.tileColor, c.tileClip, c.tileBlend,
                        c.textString, c.textXScale, c.textYScale })
        if (offset < 0) return false;
    c.ready = true;
    g_layout = c;
    return true;
}

// The canvas is PostRender's only parameter, so it is the first value in the frame's locals.
UObject* CanvasAtLocalsOffset(void* frame, int offset) {
    __try {
        u8* locals = *reinterpret_cast<u8**>(static_cast<u8*>(frame) + offset);
        if (!locals) return nullptr;
        UObject* candidate = *reinterpret_cast<UObject**>(locals);
        if (!candidate) return nullptr;
        return ReadField<UObject*>(candidate, L::object::Class) == g_layout.canvasClass ? candidate : nullptr;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return nullptr;
    }
}

UObject* FindCanvas(void* frame) {
    if (g_localsOffset >= 0) return CanvasAtLocalsOffset(frame, g_localsOffset);
    for (int offset = 0x0C; offset <= 0x30; offset += 4) {
        if (UObject* canvas = CanvasAtLocalsOffset(frame, offset)) {
            g_localsOffset = offset;
            return canvas;
        }
    }
    return nullptr;
}

template <class T>
T& CanvasField(UObject* canvas, int offset) {
    return *reinterpret_cast<T*>(reinterpret_cast<u8*>(canvas) + offset);
}

template <class T>
T& Parameter(int offset) {
    return *reinterpret_cast<T*>(g_parameters.data() + offset);
}

void ResetParameters(UObject* function) {
    g_parameters.assign(ReadField<uint16_t>(function, L::function::ParmsSize) + 16u, 0);
}

void SetDrawColor(UObject* canvas, const Color& color) {
    u8* target = &CanvasField<u8>(canvas, g_layout.drawColor);  // stored as B, G, R, A
    target[0] = color.b;
    target[1] = color.g;
    target[2] = color.r;
    target[3] = color.a;
}

// Tiles take linear color, while text and the colors clients send are screen (gamma) values.
float ToLinear(u8 value) { return std::pow(value / 255.0f, 2.2f); }

void DrawRect(UObject* canvas, const Element& e, float screenWidth, float screenHeight) {
    const CanvasLayout& c = g_layout;
    CanvasField<float>(canvas, c.curX) = e.x * screenWidth;
    CanvasField<float>(canvas, c.curY) = e.y * screenHeight;
    SetDrawColor(canvas, e.color);

    ResetParameters(c.drawTile);
    Parameter<UObject*>(c.tileTexture) = e.isImage ? e.texture : CanvasField<UObject*>(canvas, c.defaultTexture);
    Parameter<float>(c.tileWidth) = e.width * screenWidth;
    Parameter<float>(c.tileHeight) = e.height * screenHeight;
    Parameter<float>(c.tileU) = e.u;
    Parameter<float>(c.tileV) = e.v;
    Parameter<float>(c.tileUL) = e.uWidth;
    Parameter<float>(c.tileVL) = e.vHeight;
    float* linear = &Parameter<float>(c.tileColor);  // R, G, B, A
    linear[0] = ToLinear(e.color.r);
    linear[1] = ToLinear(e.color.g);
    linear[2] = ToLinear(e.color.b);
    linear[3] = e.color.a / 255.0f;
    Parameter<uint32_t>(c.tileClip) |= c.tileClipMask;
    Parameter<u8>(c.tileBlend) = BlendTranslucent;
    engine::ProcessEvent(canvas, c.drawTile, g_parameters.data());
}

bool IsLive(UObject* object, int index) {
    TArray<UObject*>* table = objects::All();
    return index >= 0 && index < table->Num && table->Data[index] == object;
}

// A font can be unloaded with its level, so its table slot is checked every time.
UObject* LiveFont(const Element& e, UObject* fallback) {
    if (!e.font) return fallback;
    TArray<UObject*>* table = objects::All();
    return e.fontIndex >= 0 && e.fontIndex < table->Num && table->Data[e.fontIndex] == e.font ? e.font : fallback;
}

void DrawString(UObject* canvas, Element& e, UObject* fallbackFont, float screenWidth, float screenHeight) {
    const CanvasLayout& c = g_layout;
    CanvasField<float>(canvas, c.curX) = e.x * screenWidth;
    CanvasField<float>(canvas, c.curY) = e.y * screenHeight;
    CanvasField<UObject*>(canvas, c.font) = LiveFont(e, fallbackFont);
    SetDrawColor(canvas, e.color);

    float scale = e.scale * screenHeight / ReferenceScreenHeight;
    int length = static_cast<int>(e.text.size()) + 1;
    ResetParameters(c.drawText);
    Parameter<FString>(c.textString) = FString{ &e.text[0], length, length };  // borrowed for the call
    Parameter<float>(c.textXScale) = scale;
    Parameter<float>(c.textYScale) = scale;
    engine::ProcessEvent(canvas, c.drawText, g_parameters.data());
}

void DrawElements(UObject* canvas) {
    const CanvasLayout& c = g_layout;
    float width = CanvasField<float>(canvas, c.clipX);
    float height = CanvasField<float>(canvas, c.clipY);
    g_screenWidth = width;
    g_screenHeight = height;

    // Put the canvas back as it was, in case anything draws after us.
    float savedX = CanvasField<float>(canvas, c.curX), savedY = CanvasField<float>(canvas, c.curY), savedZ = CanvasField<float>(canvas, c.curZ);
    CanvasField<float>(canvas, c.curZ) = 1.0f;  // the depth SetPos uses by default; at 0 nothing is visible
    uint32_t savedColor = CanvasField<uint32_t>(canvas, c.drawColor);
    UObject* savedFont = CanvasField<UObject*>(canvas, c.font);
    UObject* fallbackFont = objects::Find(DefaultFontPath);
    if (!fallbackFont) fallbackFont = savedFont;

    for (Element& element : g_elements) {
        if (element.isImage && !IsLive(element.texture, element.textureIndex)) continue;  // unloaded with its level
        if (element.isText) DrawString(canvas, element, fallbackFont, width, height);
        else DrawRect(canvas, element, width, height);
    }

    CanvasField<float>(canvas, c.curX) = savedX;
    CanvasField<float>(canvas, c.curY) = savedY;
    CanvasField<float>(canvas, c.curZ) = savedZ;
    CanvasField<uint32_t>(canvas, c.drawColor) = savedColor;
    CanvasField<UObject*>(canvas, c.font) = savedFont;
    ++g_framesDrawn;
}

bool GuardedDraw(UObject* canvas) {
    __try {
        DrawElements(canvas);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

std::vector<std::string> SplitFields(const std::string& text, size_t maxFields) {
    std::vector<std::string> fields;
    size_t start = 0;
    while (fields.size() + 1 < maxFields) {
        size_t bar = text.find('|', start);
        if (bar == std::string::npos) break;
        fields.push_back(text.substr(start, bar - start));
        start = bar + 1;
    }
    fields.push_back(text.substr(start));
    return fields;
}

bool ParseColor(const std::string& text, Color& color) {
    if (text.size() != 8) return false;
    char* end = nullptr;
    unsigned long value = std::strtoul(text.c_str(), &end, 16);
    if (*end) return false;
    color = { static_cast<u8>(value >> 24), static_cast<u8>(value >> 16), static_cast<u8>(value >> 8), static_cast<u8>(value) };
    return true;
}

float SurfaceSize(UObject* texture, const char* function) {
    std::string result;
    if (!engine::CallFunction(texture, function, {}, result)) return 0;
    size_t equals = result.find('=');
    return equals == std::string::npos ? 0 : static_cast<float>(std::atof(result.c_str() + equals + 1));
}

bool ParseImage(const std::vector<std::string>& f, Element& element, std::string& error) {
    element.isImage = true;
    element.x = static_cast<float>(std::atof(f[1].c_str()));
    element.y = static_cast<float>(std::atof(f[2].c_str()));
    element.width = static_cast<float>(std::atof(f[3].c_str()));
    element.height = static_cast<float>(std::atof(f[4].c_str()));
    if (!ParseColor(f[5], element.color)) {
        error = "bad color: " + f[5];
        return false;
    }
    element.texture = objects::Find(f[6]);
    if (!element.texture) {
        error = "texture not found: " + f[6];
        return false;
    }
    element.textureIndex = ReadField<int>(element.texture, L::object::Index);
    float textureWidth = SurfaceSize(element.texture, "GetSurfaceWidth");
    float textureHeight = SurfaceSize(element.texture, "GetSurfaceHeight");
    if (textureWidth <= 0 || textureHeight <= 0) {
        error = "not a drawable texture: " + f[6];
        return false;
    }
    element.u = static_cast<float>(std::atof(f[7].c_str())) * textureWidth;
    element.v = static_cast<float>(std::atof(f[8].c_str())) * textureHeight;
    element.uWidth = static_cast<float>(std::atof(f[9].c_str())) * textureWidth;
    element.vHeight = static_cast<float>(std::atof(f[10].c_str())) * textureHeight;
    return true;
}

bool ParseElement(const std::string& spec, Element& element, std::string& error) {
    if (spec.rfind("image|", 0) == 0) {
        std::vector<std::string> fields = SplitFields(spec, 11);
        if (fields.size() == 11) return ParseImage(fields, element, error);
        error = "expected image|x|y|w|h|RRGGBBAA|texture|u|v|uWidth|vHeight, got: " + spec;
        return false;
    }
    std::vector<std::string> f = SplitFields(spec, 7);
    if (f[0] == "rect" && f.size() == 6) {
        element.x = static_cast<float>(std::atof(f[1].c_str()));
        element.y = static_cast<float>(std::atof(f[2].c_str()));
        element.width = static_cast<float>(std::atof(f[3].c_str()));
        element.height = static_cast<float>(std::atof(f[4].c_str()));
        if (!ParseColor(f[5], element.color)) {
            error = "bad color: " + f[5];
            return false;
        }
        return true;
    }
    if (f[0] == "text" && f.size() == 7) {
        element.isText = true;
        element.x = static_cast<float>(std::atof(f[1].c_str()));
        element.y = static_cast<float>(std::atof(f[2].c_str()));
        element.scale = static_cast<float>(std::atof(f[3].c_str()));
        if (!ParseColor(f[4], element.color)) {
            error = "bad color: " + f[4];
            return false;
        }
        if (f[5] != "-") {
            element.font = objects::Find(f[5]);
            if (!element.font) {
                error = "font not found: " + f[5];
                return false;
            }
            element.fontIndex = ReadField<int>(element.font, L::object::Index);
        }
        element.text = values::Widen(f[6]);
        return true;
    }
    error = "expected rect|x|y|w|h|RRGGBBAA or text|x|y|scale|RRGGBBAA|font|text, got: " + spec;
    return false;
}

}  // namespace

bool Set(const Args& elements, std::string& output) {
    if (!g_layout.ready && !ReadLayout()) {
        output = "could not read the Canvas layout";
        return false;
    }
    std::vector<Element> parsed;
    parsed.reserve(elements.size());
    for (const std::string& spec : elements) {
        Element element;
        if (!ParseElement(spec, element, output)) return false;
        parsed.push_back(std::move(element));
    }
    g_elements = std::move(parsed);
    g_faulted = false;
    g_lastError.clear();
    output = std::to_string(g_elements.size()) + " elements";
    return true;
}

void Clear() {
    g_elements.clear();
    g_holdUntil = 0;
    g_releaseControlsOnExpiry = false;
}

void Hold(unsigned long milliseconds, bool releaseControls) {
    g_holdUntil = milliseconds ? GetTickCount64() + milliseconds : 0;
    g_releaseControlsOnExpiry = milliseconds && releaseControls;
}

std::string Status() {
    return std::to_string(g_elements.size()) + " elements, " + std::to_string(g_framesDrawn) + " frames drawn, screen " +
           std::to_string(static_cast<int>(g_screenWidth)) + "x" + std::to_string(static_cast<int>(g_screenHeight)) +
           ", locals offset " + std::to_string(g_localsOffset) + (g_lastError.empty() ? "" : ", error: " + g_lastError);
}

void DrawFrame(void* scriptFrame) {
    // While the game thread is blocked (loading screens, "Press any key"), no client call can renew a hold, so the time the
    // game spent blocked does not count against it. A client that dies while the game is running still runs out as usual.
    ULONGLONG nowTick = GetTickCount64();
    if (g_holdUntil && g_lastFrameTick && nowTick - g_lastFrameTick > 1500) g_holdUntil += nowTick - g_lastFrameTick;
    g_lastFrameTick = nowTick;

    if (g_holdUntil && GetTickCount64() >= g_holdUntil) {
        bool releaseControls = g_releaseControlsOnExpiry;
        Clear();
        if (releaseControls) {
            const std::string controller = "DishonoredGameFull_P.TheWorld:PersistentLevel.DishonoredPlayerController";
            ExecuteCommand({ "function.call", { controller, "IgnoreMoveInput", "False" } });
            ExecuteCommand({ "function.call", { controller, "IgnoreLookInput", "False" } });
        }
        return;
    }
    if (g_elements.empty() || g_faulted || !g_layout.ready) return;
    UObject* canvas = FindCanvas(scriptFrame);
    if (!canvas) {
        g_lastError = "no canvas in the PostRender frame";
        return;
    }
    if (!GuardedDraw(canvas)) {
        g_faulted = true;  // never fault every frame; the next Set tries again
        g_lastError = "drawing faulted";
    }
}

}  // namespace dh::overlay
