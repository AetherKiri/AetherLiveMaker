#pragma once
#include <stdint.h>

// Private in-process interface. The provider owns device lifetime and
// serializes access except for mix, which can run on the device thread.
typedef struct lm_host {
    void* context;
    void (*log)(void*, int32_t, const char*);
    void* (*media_symbol)(const char*);
    int32_t (*sha256)(const uint8_t*, uintptr_t, uint8_t*);
} lm_host;

typedef struct lm_frame {
    uint32_t width, height;
    uint64_t serial;
} lm_frame;

typedef struct lm_edit {
    int32_t x, y;
    int32_t start, end; // Unicode scalar offsets, independent of UTF-8 byte length.
    uint32_t length;
} lm_edit;

enum lm_event {
    LM_MOVE, LM_DOWN, LM_UP, LM_SCROLL, LM_KEYDOWN, LM_KEYUP, LM_TEXT, LM_SUSPEND
};

typedef struct lm_api {
    void* (*open)(const lm_host*, const char*, const char*, int32_t, lm_frame*);
    void (*close)(void*);
    int32_t (*tick)(void*, uint32_t, lm_frame*);
    int32_t (*event)(void*, int32_t, int32_t, float, float, float);
    int32_t (*read)(void*, uint8_t*, uintptr_t);
    void (*mix)(void*, float*, int32_t);
    // Returns 1 for a writable focused control, 0 for no focus, -1 on error.
    int32_t (*edit)(void*, lm_edit*, uint8_t*, uint32_t);
} lm_api;

#ifdef __cplusplus
extern "C" {
#endif
int32_t aether_livemaker_get_api(lm_api* api, uintptr_t size);
#ifdef __cplusplus
}
#endif
