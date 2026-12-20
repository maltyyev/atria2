#include "NativeCore.h"
#include <mach/mach.h>

// Read the current resident set at a measurement boundary. getrusage reports only a lifetime peak.
int64_t atria_resident_bytes(void) {
    mach_task_basic_info_data_t info;
    mach_msg_type_number_t count = MACH_TASK_BASIC_INFO_COUNT;
    kern_return_t result = task_info(mach_task_self(), MACH_TASK_BASIC_INFO, (task_info_t)&info, &count);
    return result == KERN_SUCCESS ? (int64_t)info.resident_size : -1;
}
