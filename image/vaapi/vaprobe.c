/*
 * vaprobe: does libva start a driver on this GPU, the way mpv inside Plex's sandbox does?
 *
 * Opens a DRM render node (default /dev/dri/renderD128, the one mpv uses first), vaInitialize()s it
 * with whatever LIBVA_DRIVER_NAME / LIBVA_DRIVERS_PATH the caller set, and asks for the decode
 * profiles. It is built against the Plex runtime's own libva (org.freedesktop.Sdk 23.08) and run
 * inside Plex's flatpak sandbox, so a "yes" here is what Plex's player will see.
 *
 * usage: vaprobe [render-node]
 * exit 0  : the driver started and offers hardware decoding for H.264 or HEVC
 * exit 2  : no render node
 * exit 3  : vaInitialize failed (the stock-driver-too-old case)
 * exit 4  : the driver started but offers no H.264/HEVC decode
 * Prints one line "ok vendor=... decode=..." or "fail: ...". Never writes anything.
 */
#include <fcntl.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>
#include <va/va.h>
#include <va/va_drm.h>

int main(int argc, char **argv)
{
    const char *node = argc > 1 ? argv[1] : "/dev/dri/renderD128";
    int fd = open(node, O_RDWR | O_CLOEXEC);
    if (fd < 0) {
        printf("fail: cannot open %s\n", node);
        return 2;
    }
    VADisplay dpy = vaGetDisplayDRM(fd);
    int major = 0, minor = 0;
    if (!dpy) {
        printf("fail: no display\n");
        return 3;
    }
    VAStatus st = vaInitialize(dpy, &major, &minor);
    if (st != VA_STATUS_SUCCESS) {
        printf("fail: vaInitialize: %s\n", vaErrorStr(st));
        return 3;
    }
    const char *vendor = vaQueryVendorString(dpy);
    int max = vaMaxNumProfiles(dpy);
    VAProfile *profiles = calloc(max > 0 ? max : 1, sizeof *profiles);
    int n = 0;
    if (!profiles || vaQueryConfigProfiles(dpy, profiles, &n) != VA_STATUS_SUCCESS) {
        printf("fail: vaQueryConfigProfiles\n");
        return 4;
    }
    int h264 = 0, hevc = 0;
    for (int i = 0; i < n; i++) {
        int is_h264 = profiles[i] == VAProfileH264Main || profiles[i] == VAProfileH264High ||
                      profiles[i] == VAProfileH264ConstrainedBaseline;
        int is_hevc = profiles[i] == VAProfileHEVCMain || profiles[i] == VAProfileHEVCMain10;
        if (!is_h264 && !is_hevc)
            continue;
        int ne = vaMaxNumEntrypoints(dpy);
        VAEntrypoint *eps = calloc(ne > 0 ? ne : 1, sizeof *eps);
        int cnt = 0;
        if (eps && vaQueryConfigEntrypoints(dpy, profiles[i], eps, &cnt) == VA_STATUS_SUCCESS) {
            for (int k = 0; k < cnt; k++) {
                if (eps[k] == VAEntrypointVLD) {
                    if (is_h264) h264 = 1;
                    if (is_hevc) hevc = 1;
                }
            }
        }
        free(eps);
    }
    printf("%s vendor=\"%s\" va=%d.%d decode=%s%s%s\n", (h264 || hevc) ? "ok" : "fail:", vendor ? vendor : "?",
           major, minor, h264 ? "h264" : "", (h264 && hevc) ? "," : "", hevc ? "hevc" : "");
    vaTerminate(dpy);
    close(fd);
    return (h264 || hevc) ? 0 : 4;
}
