#include "Textures.h"

#include <cstring>
#include <utility>
#include <vector>

#include "Allocator.h"
#include "EngineCalls.h"
#include "EngineLayout.h"
#include "Objects.h"
#include "Reflection.h"
#include "Values.h"

namespace dh::textures {
namespace {

namespace L = dh::layout;
using reflection::ResolvedProperty;

using UpdateResourceFn = void(__thiscall*)(UObject* texture);

constexpr int MaxSize = 1024;
constexpr size_t BytesPerPixel = 4;

// The engine's FTexture2DMipMap: an FUntypedBulkData followed by the size.
struct MipMap {
    uintptr_t vtable = L::TextureMipDataVtable;
    uint32_t bulkDataFlags = 0;
    int elementCount = 0;
    int offsetInFile = -1;
    int sizeOnDisk = -1;
    uint32_t savedFlags = 0;
    int savedElementCount = -1;
    int savedOffsetInFile = -1;
    int savedSizeOnDisk = -1;
    void* data = nullptr;
    uint32_t lockStatus = 0;
    void* attachedArchive = nullptr;
    uint32_t shouldFreeOnEmpty = 1;
    int sizeX = 0;
    int sizeY = 0;
};
static_assert(sizeof(MipMap) == 60, "FTexture2DMipMap is 60 bytes");

int HexDigit(char c) {
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'a' && c <= 'f') return c - 'a' + 10;
    if (c >= 'A' && c <= 'F') return c - 'A' + 10;
    return -1;
}

bool ParseHex(const std::string& text, std::vector<u8>& bytes) {
    if (text.size() % 2) return false;
    bytes.resize(text.size() / 2);
    for (size_t i = 0; i < bytes.size(); ++i) {
        int high = HexDigit(text[i * 2]);
        int low = HexDigit(text[i * 2 + 1]);
        if (high < 0 || low < 0) return false;
        bytes[i] = static_cast<u8>(high << 4 | low);
    }
    return true;
}

bool SetProperty(UObject* object, const char* name, const std::string& value, std::string& error) {
    ResolvedProperty property;
    return reflection::Resolve(object, name, property, error) &&
           values::Write(property.info, property.address, value, error);
}

// Uncompressed and without smaller mips. The rest matches the game's own item icons.
bool Describe(UObject* texture, int width, int height, std::string& error) {
    const std::pair<const char*, std::string> settings[] = {
        { "SizeX", std::to_string(width) },
        { "SizeY", std::to_string(height) },
        { "OriginalSizeX", std::to_string(width) },
        { "OriginalSizeY", std::to_string(height) },
        { "Format", "2" },    // PF_A8R8G8B8
        { "LODGroup", "16" },  // TEXTUREGROUP_UI
        { "NeverStream", "True" },
        { "SRGB", "False" },
        { "CompressionNone", "True" },
        { "MipGenSettings", "13" },  // TMGS_NoMipmaps
        { "Filter", "1" },
    };
    for (const auto& [name, value] : settings)
        if (!SetProperty(texture, name, value, error)) return false;
    return true;
}

// The blocks belong to the texture from here on: the engine frees them with its own allocators.
bool AddMip(TArray<MipMap*>* mips, const std::vector<u8>& pixels, int width, int height, std::string& error) {
    void* data = allocator::Malloc(static_cast<uint32_t>(pixels.size()));
    auto* mip = static_cast<MipMap*>(allocator::Malloc(sizeof(MipMap)));
    auto* list = static_cast<MipMap**>(allocator::ArrayRealloc(nullptr, 0, sizeof(MipMap*)));
    if (!data || !mip || !list) {
        allocator::Free(data);
        allocator::Free(mip);
        if (list) allocator::ArrayRealloc(list, sizeof(MipMap*), 0);
        error = "engine allocation failed";
        return false;
    }

    std::memcpy(data, pixels.data(), pixels.size());
    *mip = MipMap{};
    mip->elementCount = static_cast<int>(pixels.size());
    mip->data = data;
    mip->sizeX = width;
    mip->sizeY = height;
    list[0] = mip;
    *mips = TArray<MipMap*>{ list, 1, 1 };
    return true;
}

}  // namespace

bool Create(const std::string& path, int width, int height, const std::string& hexPixels, std::string& output) {
    if (std::memcmp(reinterpret_cast<const void*>(L::TextureUpdateResource), L::TextureUpdateResourcePrologue,
                    sizeof L::TextureUpdateResourcePrologue) != 0) {
        output = "texture function prologue mismatch (wrong build?)";
        return false;
    }
    if (!allocator::IsVerified()) {
        output = "engine allocator not verified";
        return false;
    }

    // Check everything that can be checked before anything is created.
    std::vector<u8> pixels;
    if (width <= 0 || height <= 0 || width > MaxSize || height > MaxSize) {
        output = "bad size: " + std::to_string(width) + "x" + std::to_string(height);
        return false;
    }
    if (!ParseHex(hexPixels, pixels) || pixels.size() != static_cast<size_t>(width) * height * BytesPerPixel) {
        output = "the pixels must be " + std::to_string(static_cast<size_t>(width) * height * BytesPerPixel) + " bytes of hex";
        return false;
    }

    size_t cut = path.rfind('.');
    if (cut == std::string::npos || cut == 0 || cut + 1 == path.size()) {
        output = "expected Package.Name: " + path;
        return false;
    }
    UObject* textureClass = objects::Find("Engine.Texture2D");
    if (!textureClass || objects::ClassName(textureClass) != "Class") {
        output = "class not found: Engine.Texture2D";
        return false;
    }
    UObject* package = objects::Find(path.substr(0, cut));
    if (!package || objects::ClassName(package) != "Package") {
        output = "package not found: " + path.substr(0, cut);
        return false;
    }

    // A texture without mips is left over from a call that failed partway, so it is finished here.
    UObject* texture = objects::Find(path);
    if (texture && objects::ClassName(texture) != "Texture2D") {
        output = path + " is a " + objects::ClassName(texture) + ", not a Texture2D";
        return false;
    }
    ResolvedProperty mips;
    if (texture) {
        if (!reflection::Resolve(texture, "Mips", mips, output)) return false;
        if (reinterpret_cast<TArray<MipMap*>*>(mips.address)->Num > 0) {
            output = "found";
            return true;
        }
    } else {
        FName name;
        if (!engine::AddName(path.substr(cut + 1), name, output)) return false;
        texture = engine::NewObject(textureClass, package, name, 0, nullptr, output);
        if (!texture || !reflection::Resolve(texture, "Mips", mips, output)) return false;
    }

    void** vtable = ReadField<void**>(texture, L::object::Vtable);
    void* updateResource = vtable[L::TextureUpdateResourceVtableSlot];
    if (updateResource != reinterpret_cast<void*>(L::TextureUpdateResource)) {
        output = "UpdateResource is not where it should be (wrong build?)";
        return false;
    }
    if (!engine::PinObject(texture, output) || !Describe(texture, width, height, output) ||
        !AddMip(reinterpret_cast<TArray<MipMap*>*>(mips.address), pixels, width, height, output))
        return false;

    reinterpret_cast<UpdateResourceFn>(updateResource)(texture);
    output = "created";
    return true;
}

}  // namespace dh::textures
