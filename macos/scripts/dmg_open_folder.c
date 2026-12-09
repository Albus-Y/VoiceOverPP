// Set the first Finder open-folder ID on the mounted HFS+ build image.
#include <arpa/inet.h>
#include <hfs/hfs_format.h>
#include <stdio.h>
#include <sys/attr.h>
#include <unistd.h>

int main(int argc, char **argv) {
    if (argc != 2) return 1;
    struct attrlist attrs = {
        .bitmapcount = ATTR_BIT_MAP_COUNT,
        .commonattr = ATTR_CMN_FNDRINFO,
        .volattr = ATTR_VOL_INFO,
    };
    struct {
        uint32_t length;
        uint32_t words[8];
    } info;
    if (getattrlist(argv[1], &attrs, &info, sizeof(info), 0) != 0) {
        perror("getattrlist");
        return 1;
    }
    info.words[2] = htonl(kHFSRootFolderID);
    if (setattrlist(argv[1], &attrs, info.words, sizeof(info.words), 0) != 0) {
        perror("setattrlist");
        return 1;
    }
    return 0;
}
