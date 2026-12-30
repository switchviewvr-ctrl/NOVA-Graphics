#define NOMINMAX
#include <windows.h>
#include <d3d11_4.h>
#include <d3d12.h>
#include <wrl/client.h>
#include <d3dcompiler.h>
#include <filesystem>
#include <mutex>
#include <atomic>
#include <cstdio>
#include <vector>
#include <chrono>
#include <fstream>
using namespace Microsoft::WRL;
#define HR(x) do{auto hr=(x);if(FAILED(hr)){printf("%d %s %08x\n",__LINE__,#x,hr);throw std::runtime_error(std::string(#x)+" hr="+std::to_string(hr));}}while(0)
// Keep a single process-lifetime reference across independent NGX sessions.
// Driver callbacks can outlive a feature, even on the D3D11 rendering path.
struct Bridge{
 ComPtr<ID3D11Device5> a;
 ComPtr<ID3D11DeviceContext4> c;
 ComPtr<ID3D12Device> b;
 ComPtr<ID3D12CommandQueue> q;
 ComPtr<ID3D11Fence> f11;
 ComPtr<ID3D12Fence> f12;
 // Only the producer signals its timeline. A later camera capture must never
 // satisfy a wait for a result that is still in flight on the other queue.
 ComPtr<ID3D11Fence> captured11;
 ComPtr<ID3D12Fence> captured12;
 UINT64 value=0;
 void bind(ID3D11Device* host){
  HR(host->QueryInterface(IID_PPV_ARGS(&a)));
  ComPtr<ID3D11DeviceContext> ctx;host->GetImmediateContext(&ctx);HR(ctx.As(&c));
  ComPtr<IDXGIDevice> dx;HR(a.As(&dx));ComPtr<IDXGIAdapter> adapter;HR(dx->GetAdapter(&adapter));
  HR(D3D12CreateDevice(adapter.Get(),D3D_FEATURE_LEVEL_11_0,IID_PPV_ARGS(&b)));
  D3D12_COMMAND_QUEUE_DESC desc={};desc.Type=D3D12_COMMAND_LIST_TYPE_DIRECT;HR(b->CreateCommandQueue(&desc,IID_PPV_ARGS(&q)));
  HR(b->CreateFence(0,D3D12_FENCE_FLAG_SHARED,IID_PPV_ARGS(&f12)));
  HANDLE h;HR(b->CreateSharedHandle(f12.Get(),nullptr,GENERIC_ALL,nullptr,&h));
  auto hr0=a->OpenSharedFence(h,IID_PPV_ARGS(&f11));CloseHandle(h);HR(hr0);
  HR(b->CreateFence(0,D3D12_FENCE_FLAG_SHARED,IID_PPV_ARGS(&captured12)));
  HR(b->CreateSharedHandle(captured12.Get(),nullptr,GENERIC_ALL,nullptr,&h));
  hr0=a->OpenSharedFence(h,IID_PPV_ARGS(&captured11));CloseHandle(h);HR(hr0);
 }
 struct Pair{ComPtr<ID3D11Texture2D> view;ComPtr<ID3D12Resource> tex;UINT w,h;ComPtr<ID3D12Resource> buffer;};
 Pair make(UINT w,UINT height,DXGI_FORMAT format){Pair p; p.w=w;p.h=height;
  D3D11_TEXTURE2D_DESC desc={p.w,p.h,1,1,format,{1,0},D3D11_USAGE_DEFAULT,D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_UNORDERED_ACCESS|D3D11_BIND_RENDER_TARGET,0,D3D11_RESOURCE_MISC_SHARED_NTHANDLE|D3D11_RESOURCE_MISC_SHARED};
  HR(a->CreateTexture2D(&desc,nullptr,&p.view));
  ComPtr<IDXGIResource1> dx;HR(p.view.As(&dx));
  HANDLE h;HR(dx->CreateSharedHandle(nullptr,DXGI_SHARED_RESOURCE_READ|DXGI_SHARED_RESOURCE_WRITE,nullptr,&h));
  auto hr0=b->OpenSharedHandle(h,IID_PPV_ARGS(&p.tex));CloseHandle(h);HR(hr0);
  return p;
 }
};
