// Every address and offset that is specific to Dishonored Steam build 8335061.
// The exe has no ASLR, so these are absolute. If the game updates, this is the file to re-derive.
#pragma once
#include <cstdint>

namespace dh::layout {

inline constexpr const char* GameBuild = "8335061";
inline constexpr uint32_t ExpectedExeTimestamp = 0x620EAE07;  // 2022-02-17 20:20:23 UTC

// Global variables
inline constexpr uintptr_t GNames = 0x01435674;   // TArray<FNameEntry*>
inline constexpr uintptr_t GObjects = 0x01423630; // TArray<UObject*>
inline constexpr uintptr_t GMalloc = 0x0140A90C;  // FMalloc*
inline constexpr uintptr_t GError = 0x0140A8F8;

// Engine functions
inline constexpr uintptr_t ProcessEvent = 0x00470640;
inline constexpr uintptr_t ProcessInternal = 0x0045FF10;       // shared native entry of script functions
inline constexpr uintptr_t StaticConstructObject = 0x004955A0;
inline constexpr uintptr_t FNameConstructor = 0x00449730;
inline constexpr uintptr_t ArrayRealloc = 0x004246E0;          // realloc(ptr, oldBytes, newBytes, align), cdecl
inline constexpr uintptr_t AkBankLoad = 0x004C7210;       // loads "<object name>.pck", then the bank, thiscall
inline constexpr uintptr_t AkBankUnload = 0x004C7680;     // does nothing if m_AkPackageID is 0, thiscall
inline constexpr uintptr_t AkEventUpdateId = 0x004C7840;  // sets m_akID from the object's name, thiscall
inline constexpr uintptr_t TextureUpdateResource = 0x00565990;  // UTexture::UpdateResource, sends the pixels to the GPU, thiscall
inline constexpr uintptr_t LoadPackage = 0x004A9F60;  // UObject::LoadPackage(outer, file name, flags), cdecl, returns the package or null

// Engine classes that are not UObjects
inline constexpr uintptr_t TextureMipDataVtable = 0x00FF07E4;  // the bulk data inside FTexture2DMipMap

// Function prologues, checked before the function is patched or called
inline constexpr uint8_t ProcessEventPrologue[5] = { 0x55, 0x8B, 0xEC, 0x6A, 0xFF };
inline constexpr uint8_t StaticConstructObjectPrologue[10] = { 0x55, 0x8B, 0xEC, 0x6A, 0xFF, 0x68, 0xE3, 0xD8, 0xF1, 0x00 };
inline constexpr uint8_t FNameConstructorPrologue[9] = { 0x55, 0x8B, 0xEC, 0x81, 0xEC, 0x98, 0x0C, 0x00, 0x00 };
inline constexpr uint8_t AkBankLoadPrologue[10] = { 0x55, 0x8B, 0xEC, 0x6A, 0xFF, 0x68, 0xB0, 0xF2, 0xF1, 0x00 };
inline constexpr uint8_t AkBankUnloadPrologue[10] = { 0x55, 0x8B, 0xEC, 0x6A, 0xFF, 0x68, 0x78, 0x65, 0xF1, 0x00 };
inline constexpr uint8_t AkEventUpdateIdPrologue[10] = { 0x55, 0x8B, 0xEC, 0x6A, 0xFF, 0x68, 0x78, 0x65, 0xF1, 0x00 };
inline constexpr uint8_t TextureUpdateResourcePrologue[10] = { 0x56, 0x8B, 0xF1, 0x80, 0xBE, 0x14, 0x01, 0x00, 0x00, 0x1A };
inline constexpr uint8_t LoadPackagePrologue[10] = { 0x55, 0x8B, 0xEC, 0x6A, 0xFF, 0x68, 0x9D, 0xED, 0xF1, 0x00 };

// Virtual function table slots
inline constexpr int ProcessEventVtableSlot = 59;
inline constexpr int TextureUpdateResourceVtableSlot = 77;  // offset 0x134
inline constexpr int PickupGiveVtableSlot = 240;  // per-class "give" function of DisPickup_Base classes

// Exe sections
inline constexpr uintptr_t CodeStart = 0x00401000;
inline constexpr uintptr_t CodeEnd = 0x00F94000;
inline constexpr uintptr_t DataStart = 0x01269000;
inline constexpr uintptr_t DataEnd = 0x01485000;
inline constexpr uintptr_t InitializedDataEnd = 0x01269000 + 0x0021B3BC;

// Allocator free function, used by the crash diagnostics to recognize a fault inside it
inline constexpr uintptr_t SmallPoolFreeStart = 0x00420EA0;
inline constexpr uintptr_t SmallPoolFreeEnd = 0x00421200;

// Field offsets
namespace object {
inline constexpr uintptr_t Vtable = 0x00, Index = 0x04, Outer = 0x24, Name = 0x28, Class = 0x30;
}
namespace field {
inline constexpr uintptr_t Next = 0x38;
}
namespace structure {
inline constexpr uintptr_t Super = 0x44, Children = 0x48, PropertySize = 0x4C;
}
namespace property {
inline constexpr uintptr_t ArrayDimension = 0x3C, ElementSize = 0x40, Flags = 0x44, Offset = 0x5C, Extra = 0x6C;
}
namespace function {
inline constexpr uintptr_t Flags = 0x80, NativeIndex = 0x84, ParmCount = 0x91, ParmsSize = 0x92, ReturnOffset = 0x94, Func = 0x9C;
}
namespace name_entry {
inline constexpr uintptr_t Text = 0x10;
}

// Object flags
inline constexpr unsigned __int64 ObjectIsPinned = 0x4000;       // RF_RootSet
inline constexpr unsigned __int64 ObjectIsPublic = 0x400000000;  // RF_Public

// Property flags
inline constexpr uint32_t PropertyIsParm = 0x80, PropertyIsOutParm = 0x100, PropertyIsReturnParm = 0x400;

}  // namespace dh::layout
