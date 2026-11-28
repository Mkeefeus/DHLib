#include "Objects.h"

#include <cctype>
#include <cstdlib>
#include <cstring>
#include <unordered_map>

#include "EngineLayout.h"

namespace dh::objects {
namespace {

namespace L = dh::layout;

struct CachedObject {
    UObject* object;
    int index;
};

std::unordered_map<std::string, CachedObject> g_pathCache;
UObject* g_playerController = nullptr;
int g_playerControllerIndex = -1;

bool SamePath(const std::string& a, const std::string& b) {
    if (a.size() != b.size()) return false;
    for (size_t i = 0; i < a.size(); ++i) {
        char x = a[i] == ':' ? '.' : a[i];
        char y = b[i] == ':' ? '.' : b[i];
        if (std::tolower(static_cast<unsigned char>(x)) != std::tolower(static_cast<unsigned char>(y))) return false;
    }
    return true;
}

// True if the object table slot still holds this pointer.
// Checked before dereferencing, because a level change may have freed the object.
bool SlotHolds(int index, UObject* object) {
    TArray<UObject*>* table = All();
    return index >= 0 && index < table->Num && table->Data[index] == object;
}

}  // namespace

TArray<void*>* Names() { return reinterpret_cast<TArray<void*>*>(L::GNames); }
TArray<UObject*>* All() { return reinterpret_cast<TArray<UObject*>*>(L::GObjects); }

const char* NameText(int index) {
    TArray<void*>* names = Names();
    if (index < 0 || index >= names->Num || !names->Data[index]) return "<badname>";
    return static_cast<const char*>(names->Data[index]) + L::name_entry::Text;
}

std::string ToString(FName name) {
    std::string text = NameText(name.Index);
    if (name.Number > 0) text += "_" + std::to_string(name.Number - 1);
    return text;
}

std::string Name(UObject* object) { return object ? ToString(ReadField<FName>(object, L::object::Name)) : "None"; }
UObject* Class(UObject* object) { return object ? ReadField<UObject*>(object, L::object::Class) : nullptr; }
UObject* Outer(UObject* object) { return object ? ReadField<UObject*>(object, L::object::Outer) : nullptr; }
std::string ClassName(UObject* object) { return Name(Class(object)); }

std::string PathName(UObject* object) {
    if (!object) return "None";
    UObject* outer = Outer(object);
    if (!outer) return Name(object);
    UObject* outerOuter = Outer(outer);
    // UE3 uses ':' when the outer is not a package but the outer's outer is.
    char separator = (ClassName(outer) != "Package" && outerOuter && ClassName(outerOuter) == "Package") ? ':' : '.';
    return PathName(outer) + separator + Name(object);
}

bool IsA(UObject* object, const char* className) {
    for (UObject* c = Class(object); c; c = ReadField<UObject*>(c, L::structure::Super))
        if (Name(c) == className) return true;
    return false;
}

std::vector<FName> FindNames(const std::string& text) {
    std::vector<FName> found;
    std::string base = text;
    int number = 0;
    size_t underscore = text.rfind('_');
    bool hasNumericSuffix = underscore != std::string::npos && underscore + 1 < text.size() &&
                            text.find_first_not_of("0123456789", underscore + 1) == std::string::npos &&
                            !(text[underscore + 1] == '0' && underscore + 2 < text.size());
    if (hasNumericSuffix) {
        base = text.substr(0, underscore);
        number = std::atoi(text.c_str() + underscore + 1) + 1;
    }
    TArray<void*>* names = Names();
    for (int i = 0; i < names->Num; ++i) {
        if (!names->Data[i]) continue;
        const char* entry = static_cast<const char*>(names->Data[i]) + L::name_entry::Text;
        if (number && _stricmp(entry, base.c_str()) == 0) found.push_back({ i, number });
        if (_stricmp(entry, text.c_str()) == 0) found.push_back({ i, 0 });
    }
    return found;
}

UObject* Find(const std::string& path) {
    auto cached = g_pathCache.find(path);
    if (cached != g_pathCache.end()) {
        if (SlotHolds(cached->second.index, cached->second.object) && SamePath(PathName(cached->second.object), path))
            return cached->second.object;
        g_pathCache.erase(cached);
    }

    size_t cut = path.find_last_of(".:");
    std::vector<FName> candidates = FindNames(cut == std::string::npos ? path : path.substr(cut + 1));
    TArray<UObject*>* table = All();
    for (int i = 0; i < table->Num; ++i) {
        UObject* object = table->Data[i];
        if (!object) continue;
        FName name = ReadField<FName>(object, L::object::Name);
        for (const FName& candidate : candidates) {
            if (candidate.Index != name.Index || candidate.Number != name.Number) continue;
            if (SamePath(PathName(object), path)) {
                g_pathCache[path] = { object, i };
                return object;
            }
            break;
        }
    }
    return nullptr;
}

UObject* LocalPlayerController() {
    if (g_playerController && SlotHolds(g_playerControllerIndex, g_playerController) &&
        IsA(g_playerController, "PlayerController"))
        return g_playerController;

    g_playerController = nullptr;
    g_playerControllerIndex = -1;
    TArray<UObject*>* table = All();
    for (int i = 0; i < table->Num; ++i) {
        UObject* object = table->Data[i];
        if (!object || ClassName(object) != "DishonoredPlayerController") continue;
        if (Name(object).rfind("Default__", 0) == 0) continue;
        g_playerController = object;  // keep the last live one
        g_playerControllerIndex = i;
    }
    return g_playerController;
}

}  // namespace dh::objects
