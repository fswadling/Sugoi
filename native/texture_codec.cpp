// Native texture codec shim for Sugoi (spec 115).
// Exposes a small C ABI over vendored bc7enc (BC7) and rgbcx (BC5) codecs and owns the process-wide
// shared CPU compression pool. See specs/115-fast-bc7-encoding/contracts/native-codec.md.

#include <algorithm>
#include <atomic>
#include <cmath>
#include <condition_variable>
#include <cstdint>
#include <cstring>
#include <deque>
#include <functional>
#include <mutex>
#include <thread>
#include <vector>

#include "bc7enc.h"
#include "bc7decomp.h"
#define RGBCX_IMPLEMENTATION
#include "rgbcx.h"

namespace {

int configuredWorkerCount() {
    unsigned int hw = std::thread::hardware_concurrency();
    return hw > 0 ? static_cast<int>(hw) : 1;
}

struct BatchState {
    std::mutex Mutex;
    std::condition_variable Done;
    int Remaining = 0;
};

struct Task {
    BatchState* Batch = nullptr;
    std::function<void()> Fn;
};

class WorkerPool {
public:
    explicit WorkerPool(int count) {
        try {
            Threads.reserve(static_cast<size_t>(count));
            for (int i = 0; i < count; ++i) {
                Threads.emplace_back([this] { workerLoop(); });
            }
        } catch (...) {
            {
                std::lock_guard<std::mutex> lock(Mutex);
                Stopping = true;
            }
            Wake.notify_all();
            for (auto& t : Threads) {
                if (t.joinable()) t.join();
            }
            throw;
        }
    }

    ~WorkerPool() {
        {
            std::lock_guard<std::mutex> lock(Mutex);
            Stopping = true;
        }
        Wake.notify_all();
        for (auto& t : Threads) {
            if (t.joinable()) t.join();
        }
    }

    WorkerPool(const WorkerPool&) = delete;
    WorkerPool& operator=(const WorkerPool&) = delete;

    void runAll(std::vector<std::function<void()>> jobs) {
        if (jobs.empty()) return;
        BatchState batch;
        batch.Remaining = static_cast<int>(jobs.size());
        {
            std::lock_guard<std::mutex> lock(Mutex);
            for (auto& fn : jobs) {
                Task task;
                task.Batch = &batch;
                task.Fn = std::move(fn);
                Queue.push_back(std::move(task));
            }
        }
        Wake.notify_all();
        std::unique_lock<std::mutex> lock(batch.Mutex);
        batch.Done.wait(lock, [&batch] { return batch.Remaining == 0; });
    }

private:
    void workerLoop() {
        for (;;) {
            Task task;
            {
                std::unique_lock<std::mutex> lock(Mutex);
                Wake.wait(lock, [this] { return Stopping || !Queue.empty(); });
                if (Stopping && Queue.empty()) return;
                task = std::move(Queue.front());
                Queue.pop_front();
            }
            try {
                task.Fn();
            } catch (...) {
                // Never let an exception escape a worker thread; the batch still completes.
            }
            {
                std::lock_guard<std::mutex> lock(task.Batch->Mutex);
                if (--task.Batch->Remaining == 0) task.Batch->Done.notify_one();
            }
        }
    }

    std::mutex Mutex;
    std::condition_variable Wake;
    std::deque<Task> Queue;
    std::vector<std::thread> Threads;
    bool Stopping = false;
};

WorkerPool& sharedPool() {
    static WorkerPool pool(configuredWorkerCount());
    return pool;
}

std::once_flag gCodecInit;
void initCodec() {
    std::call_once(gCodecInit, [] {
        bc7enc_compress_block_init();
        rgbcx::init();
    });
}

std::atomic<int> gActiveJobs{0};
std::atomic<int> gPeakActiveJobs{0};

void notePeak(int active) {
    int previous = gPeakActiveJobs.load(std::memory_order_relaxed);
    while (active > previous &&
           !gPeakActiveJobs.compare_exchange_weak(previous, active, std::memory_order_relaxed)) {}
}

struct ActiveJobGuard {
    ActiveJobGuard() {
        int active = gActiveJobs.fetch_add(1, std::memory_order_relaxed) + 1;
        notePeak(active);
    }
    ~ActiveJobGuard() {
        gActiveJobs.fetch_sub(1, std::memory_order_relaxed);
    }
};

int chunkCount(int rows, int threads, int poolWorkers) {
    int requested = threads == 0 ? poolWorkers : std::min(threads, poolWorkers);
    if (requested < 1) requested = 1;
    return std::min(rows, requested);
}

template <typename EncodeBlock>
void encodeBlocks(const uint8_t* rgba, int width, int height, uint8_t* out, int threads,
                  EncodeBlock encodeBlock) {
    const int blocksWidth = width / 4;
    const int blocksHeight = height / 4;
    const int chunks = chunkCount(blocksHeight, threads, configuredWorkerCount());
    std::vector<std::function<void()>> jobs;
    jobs.reserve(static_cast<size_t>(chunks));
    for (int chunk = 0; chunk < chunks; ++chunk) {
        const int startRow = (blocksHeight * chunk) / chunks;
        const int endRow = (blocksHeight * (chunk + 1)) / chunks;
        jobs.emplace_back([=, &encodeBlock] {
            ActiveJobGuard active;
            uint8_t block[64];
            for (int by = startRow; by < endRow; ++by) {
                for (int bx = 0; bx < blocksWidth; ++bx) {
                    for (int ry = 0; ry < 4; ++ry) {
                        const uint8_t* src =
                            rgba + (static_cast<size_t>(by * 4 + ry) * width + bx * 4) * 4;
                        std::memcpy(block + ry * 16, src, 16);
                    }
                    encodeBlock(out + (static_cast<size_t>(by) * blocksWidth + bx) * 16, block);
                }
            }
        });
    }
    sharedPool().runAll(std::move(jobs));
}

void decodeBlocks(const uint8_t* blocks, int width, int height, uint8_t* out,
                  void (*decodeBlock)(const uint8_t*, uint8_t*)) {
    const int blocksWidth = (width + 3) / 4;
    const int blocksHeight = (height + 3) / 4;
    uint8_t decoded[64];
    for (int by = 0; by < blocksHeight; ++by) {
        for (int bx = 0; bx < blocksWidth; ++bx) {
            const uint8_t* src = blocks + (static_cast<size_t>(by) * blocksWidth + bx) * 16;
            decodeBlock(src, decoded);
            const int maxY = std::min(4, height - by * 4);
            const int maxX = std::min(4, width - bx * 4);
            for (int ry = 0; ry < maxY; ++ry) {
                for (int rx = 0; rx < maxX; ++rx) {
                    const uint8_t* pixel = decoded + (ry * 4 + rx) * 4;
                    uint8_t* dst = out + (static_cast<size_t>(by * 4 + ry) * width + bx * 4 + rx) * 4;
                    std::memcpy(dst, pixel, 4);
                }
            }
        }
    }
}

void decodeBc7Block(const uint8_t* src, uint8_t* dst) {
    bc7decomp::color_rgba pixels[16];
    bool ok = bc7decomp::unpack_bc7(src, pixels);
    if (!ok) {
        std::memset(dst, 0, 64);
        return;
    }
    for (int i = 0; i < 16; ++i) {
        std::memcpy(dst + i * 4, pixels[i].m_comps, 4);
    }
}

void decodeBc5Block(const uint8_t* src, uint8_t* dst) {
    std::memset(dst, 0, 64);
    for (int i = 0; i < 16; ++i) dst[i * 4 + 3] = 255;
    rgbcx::unpack_bc5(src, dst, 0, 1, 4);
}

}  // namespace

extern "C" {

int sugoi_bc7_encode(const uint8_t* rgba, int width, int height, uint8_t* outBlocks, int threads) {
    try {
        if (rgba == nullptr || outBlocks == nullptr) return 1;
        if (width <= 0 || height <= 0 || (width % 4) != 0 || (height % 4) != 0) return 1;
        if (threads < 0) return 1;
        initCodec();
        bc7enc_compress_block_params params;
        bc7enc_compress_block_params_init(&params);
        bc7enc_compress_block_params_init_linear_weights(&params);
        params.m_uber_level = 0;
        params.m_max_partitions_mode = BC7ENC_MAX_PARTITIONS1;
        // Blocks whose 16 texels share one alpha use mode 6 only so constant alpha stays within
        // 1 LSB (FR-003); varying-alpha cutout blocks keep modes 5/7 for the best RGB/alpha edges.
        bc7enc_compress_block_params constantAlphaParams = params;
        constantAlphaParams.m_use_mode5_for_alpha = BC7ENC_FALSE;
        constantAlphaParams.m_use_mode7_for_alpha = BC7ENC_FALSE;
        encodeBlocks(rgba, width, height, outBlocks, threads,
                     [&params, &constantAlphaParams](uint8_t* dst, const uint8_t* block) {
                         const uint8_t alpha = block[3];
                         bool constantAlpha = true;
                         for (int i = 1; i < 16; ++i) {
                             if (block[i * 4 + 3] != alpha) {
                                 constantAlpha = false;
                                 break;
                             }
                         }
                         bc7enc_compress_block(dst, block,
                                               constantAlpha ? &constantAlphaParams : &params);
                     });
        return 0;
    } catch (...) {
        return 2;
    }
}

int sugoi_bc5_encode(const uint8_t* rgba, int width, int height, uint8_t* outBlocks, int threads) {
    try {
        if (rgba == nullptr || outBlocks == nullptr) return 1;
        if (width <= 0 || height <= 0 || (width % 4) != 0 || (height % 4) != 0) return 1;
        if (threads < 0) return 1;
        initCodec();
        encodeBlocks(rgba, width, height, outBlocks, threads,
                     [](uint8_t* dst, const uint8_t* block) {
                         rgbcx::encode_bc5(dst, block, 0, 1, 4);
                     });
        return 0;
    } catch (...) {
        return 2;
    }
}

int sugoi_bc7_decode(const uint8_t* blocks, int width, int height, uint8_t* outRgba) {
    try {
        if (blocks == nullptr || outRgba == nullptr) return 1;
        if (width <= 0 || height <= 0) return 1;
        initCodec();
        decodeBlocks(blocks, width, height, outRgba, &decodeBc7Block);
        return 0;
    } catch (...) {
        return 2;
    }
}

int sugoi_bc5_decode(const uint8_t* blocks, int width, int height, uint8_t* outRgba) {
    try {
        if (blocks == nullptr || outRgba == nullptr) return 1;
        if (width <= 0 || height <= 0) return 1;
        initCodec();
        decodeBlocks(blocks, width, height, outRgba, &decodeBc5Block);
        return 0;
    } catch (...) {
        return 2;
    }
}

int sugoi_codec_worker_count(void) {
    return configuredWorkerCount();
}

int sugoi_codec_peak_active_workers(void) {
    return gPeakActiveJobs.load(std::memory_order_relaxed);
}

}  // extern "C"
