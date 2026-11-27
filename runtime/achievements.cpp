#include "psx.h"
#include "rc_client.h"
#include "rc_api_request.h"
#include "md5.h"
#include <windows.h>
#include <winhttp.h>
#include <algorithm>
#include <chrono>
#include <future>
#include <list>
#include <string>
#include <cstring>
#include <cstdlib>

namespace psx {
void ra_notify(unsigned id);
void set_message(const std::string&);
#include "ra_titles_pt.h"
static const char* ra_title_pt(unsigned id) {
    for (const RaTitlePt& t : kRaTitlesPt) if (t.id == id) return t.title;
    return nullptr;
}
namespace {
rc_client_t* client;
std::string disc_hash;
struct Response { std::string body; int status = -1; };
struct Pending { std::future<Response> result; rc_client_server_callback_t callback; void* data; };
std::list<Pending> jobs;
struct Handle {
    HINTERNET h;
    ~Handle() { if(h) WinHttpCloseHandle(h); }
};

Response request(std::string data) {
    Response reply;
    Handle session{WinHttpOpen(L"GTRecomp/1.0", WINHTTP_ACCESS_TYPE_DEFAULT_PROXY, nullptr, nullptr, 0)};
    if (!session.h) return reply;
    WinHttpSetTimeouts(session.h, 5000, 7000, 10000, 10000);
    // Windows 7 only offers TLS 1.0 by default; retroachievements.org requires TLS 1.2.
    // Newer Windows already allows TLS 1.2+ and keeps its own defaults (TLS 1.3 included).
    OSVERSIONINFOW os{sizeof os};
    typedef LONG (WINAPI *RtlGetVersionFn)(OSVERSIONINFOW *);
    auto rtl = (RtlGetVersionFn)(void *)GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "RtlGetVersion");
    if (rtl && rtl(&os) == 0 && (os.dwMajorVersion < 6 || (os.dwMajorVersion == 6 && os.dwMinorVersion < 3))) {
        DWORD protocols = 0x00000200 /*TLS 1.1*/ | 0x00000800 /*TLS 1.2*/;
        WinHttpSetOption(session.h, WINHTTP_OPTION_SECURE_PROTOCOLS, &protocols, sizeof protocols);
    }
    Handle host{WinHttpConnect(session.h,L"retroachievements.org",INTERNET_DEFAULT_HTTPS_PORT,0)};
    if (!host.h) return reply;
    Handle req{WinHttpOpenRequest(host.h,L"POST",L"/dorequest.php",nullptr,nullptr,nullptr,WINHTTP_FLAG_SECURE)};
    if (!req.h) return reply;
    DWORD redirects=WINHTTP_OPTION_REDIRECT_POLICY_NEVER;
    if (!WinHttpSetOption(req.h,WINHTTP_OPTION_REDIRECT_POLICY,&redirects,sizeof redirects)) return reply;
    if (!WinHttpSendRequest(req.h,L"Content-Type: application/x-www-form-urlencoded",-1L,data.data(),(DWORD)data.size(),(DWORD)data.size(),0)
        || !WinHttpReceiveResponse(req.h,nullptr)) return reply;
    DWORD code=0,len=sizeof code;
    if (!WinHttpQueryHeaders(req.h,WINHTTP_QUERY_STATUS_CODE|WINHTTP_QUERY_FLAG_NUMBER,nullptr,&code,&len,nullptr)) return reply;
    char buffer[16384]; DWORD count;
    while (WinHttpReadData(req.h,buffer,sizeof buffer,&count)) {
        if (!count) {reply.status=(int)code; break;}
        if (reply.body.size()+count>8388608) return Response{};
        reply.body.append(buffer,count);
    }
    return reply;
}
void send(const rc_api_request_t* req,rc_client_server_callback_t callback,void* data,rc_client_t*) {
    if(req->post_data && std::string(req->url)=="https://retroachievements.org/dorequest.php") {
        jobs.push_back({std::async(std::launch::async,request,std::string(req->post_data)),callback,data});
        return;
    }
    rc_api_server_response_t res{"",0,-1}; callback(&res,data);
}
uint32_t read_ram(uint32_t address,uint8_t* out,uint32_t size,rc_client_t*) {
    if(address>=sizeof(g_ram)) return 0;
    size=std::min(size,(uint32_t)sizeof(g_ram)-address);
    memcpy(out,g_ram+address,size); return size;
}
// RetroAchievements identifies a PS1 disc by the MD5 of its boot executable's name and contents:
// GT1, GT2 Arcade and GT2 Simulation each have their own set.
std::string identify() {
    const std::string boot=disc_boot_name();
    if(boot.empty()) return {};
    const char* name=boot.c_str();
    int lba,length; uint8_t raw[2352], digest[16];
    if(!cd_find_file(name,&lba,&length)||!cd_read_sector_raw(lba,raw)||memcmp(raw+24,"PS-X EXE",8)) return {};
    uint32_t payload; memcpy(&payload,raw+24+28,4);
    if(length<2048 || payload>(uint32_t)(length-2048)) return {};
    md5_state_t md; md5_init(&md); md5_append(&md,(const uint8_t*)name,boot.size());
    for(uint32_t remaining=payload+2048;remaining; ++lba) {
        if(!cd_read_sector_raw(lba,raw)) return {};
        uint32_t bytes=std::min(remaining,2048u); md5_append(&md,raw+24,bytes); remaining-=bytes;
    }
    md5_finish(&md,digest); char hash[33]={};
    for(unsigned i=0;i<16;++i) snprintf(hash+i*2,3,"%02x",digest[i]);
    return hash;
}
void loaded(int result,const char*,rc_client_t*,void*) {
    if(result) set_message("RetroAchievements: falha ao carregar conquistas");
    else LOGI("RetroAchievements: casual session ready");
}
void logged(int result,const char*,rc_client_t* c,void*) {
    if(result) {set_message("RetroAchievements: falha no login");return;}
    rc_client_begin_load_game(c,disc_hash.c_str(),loaded,nullptr);
}
}
void ra_init() {
    const char* env_user = getenv("GT_RA_USER");
    const char* env_token = getenv("GT_RA_TOKEN");
    const std::string user = env_user ? env_user : "";
    const std::string token = env_token ? env_token : "";
    _putenv_s("GT_RA_USER", "");
    _putenv_s("GT_RA_TOKEN", "");
    SetEnvironmentVariableA("GT_RA_USER", nullptr);
    SetEnvironmentVariableA("GT_RA_TOKEN", nullptr);
    if(user.empty() || token.empty()) return;
    disc_hash=identify(); LOGI("RetroAchievements: disc %s",disc_hash.c_str());
    // GT1 (the recompiled disc) must match exactly; a GT2 disc is checked by the server
    if(!gt2_boot && disc_hash!="13e08c49ab6e0a39d738913c68a971af") return;
    if(disc_hash.empty()) return;
    client=rc_client_create(read_ram,send);
    if(!client) return;
    rc_client_set_hardcore_enabled(client,0);
    rc_client_set_allow_background_memory_reads(client,0);
    rc_client_set_event_handler(client,[](const rc_client_event_t* e,rc_client_t*){
        if(e->type==RC_CLIENT_EVENT_ACHIEVEMENT_TRIGGERED && e->achievement) {
            { const char* pt = ra_title_pt(e->achievement->id);
              set_message(std::string("Conquista: ")+(pt ? pt : e->achievement->title)); }
            ra_notify(e->achievement->id);
        }
        if(e->type==RC_CLIENT_EVENT_SERVER_ERROR) set_message("RetroAchievements: falha na sincronização");
    });
    rc_client_begin_login_with_token(client,user.c_str(),token.c_str(),logged,nullptr);
}
static void pump() {
    if(!client) return;
    for(auto it=jobs.begin();it!=jobs.end();) {
        if(it->result.wait_for(std::chrono::seconds(0))!=std::future_status::ready){++it;continue;}
        Response r=it->result.get(); auto callback=it->callback;void* data=it->data;it=jobs.erase(it);
        rc_api_server_response_t res{r.body.c_str(),r.body.size(),r.status}; callback(&res,data);
    }
}
void ra_frame() {
    if (client) { pump(); rc_client_do_frame(client); }
}
void ra_finish() {
    auto until=std::chrono::steady_clock::now()+std::chrono::seconds(3);
    while(client && !jobs.empty() && std::chrono::steady_clock::now()<until) { pump(); Sleep(10); }
}
void ra_reset() { if(client) rc_client_reset(client); }
}
