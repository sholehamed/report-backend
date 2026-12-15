/* Disposable acceptance fixture, not a component of the deployed sanitizer. */
#include <stdio.h>
#include <unistd.h>
#include <ifaddrs.h>
#include <net/if.h>
#include <sys/resource.h>

int main(int argc,char **argv)
{
    if(argc!=3) return 1;
    if(access("/etc/passwd",F_OK)==0 || access("/home",F_OK)==0 ||
       access("/proc/self",F_OK)==0 || access("/opt/ots",W_OK)==0 ||
       access(argv[1],W_OK)==0) return 2;
    struct ifaddrs *interfaces=NULL;
    if(getifaddrs(&interfaces)!=0) return 3;
    for(struct ifaddrs *p=interfaces;p;p=p->ifa_next) {
        if(!(p->ifa_flags & IFF_LOOPBACK)) { freeifaddrs(interfaces);return 4; }
    }
    freeifaddrs(interfaces);
    struct rlimit limit;
    if(getrlimit(RLIMIT_FSIZE,&limit)!=0 || limit.rlim_cur>64000000) return 5;
    if(getrlimit(RLIMIT_AS,&limit)!=0 || limit.rlim_cur>1073741824) return 6;
    if(getrlimit(RLIMIT_CPU,&limit)!=0 || limit.rlim_cur>20) return 7;
    FILE *input=fopen(argv[1],"rb");
    if(!input) return 8;
    fclose(input);
    FILE *out=fopen(argv[2],"wb");
    if(!out) return 9;
    if(fputs("isolation-ok",out)<0) { fclose(out);return 10; }
    return fclose(out)!=0;
}
