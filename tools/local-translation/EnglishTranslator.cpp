// Adapted from MSpeech (MIT) / mboard-mac tools/local-translation (EnglishTranslator.mm).
// Freococo MyanmarTranslator 210M Pro. Native inference based on the author's Apache-2.0 model.
#include "EnglishTranslator.h"
#include "blas.hpp"
#include <sentencepiece_processor.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <fstream>
#include <memory>
#include <stdexcept>
#include <string>
#include <vector>

namespace {

using Floats = std::vector<float>;
using Weight = const uint16_t *;
constexpr int width = 768, head = 64, inner = 2816, layers = 8, vocab = 65664;
constexpr int burmese = 65536, english = 65537, bos = 1, eos = 2, maxInput = 128, maxOutput = 192;

void require(bool ok) {
    if (!ok) throw std::runtime_error("Invalid translation model. Remove it and download it again.");
}

void expand(Weight source, float *dest, size_t count) {
    for (size_t i = 0; i < count; ++i) {
        uint32_t bits = uint32_t(source[i]) << 16;
        std::memcpy(dest + i, &bits, sizeof(bits));
    }
}

// Minimal safetensors header lookup: finds "name":{..."dtype":"BF16"..."shape":[...]..."data_offsets":[a,b]}
struct TensorEntry {
    size_t start = 0, end = 0;
    int rows = 0, cols = 0;
};

std::string json_slice_object(const std::string &json, const std::string &key) {
    std::string needle = "\"" + key + "\":";
    size_t pos = json.find(needle);
    require(pos != std::string::npos);
    pos = json.find('{', pos + needle.size());
    require(pos != std::string::npos);
    int depth = 0;
    for (size_t i = pos; i < json.size(); ++i) {
        if (json[i] == '{') ++depth;
        else if (json[i] == '}') {
            if (--depth == 0) return json.substr(pos, i - pos + 1);
        }
    }
    require(false);
    return {};
}

std::string json_string(const std::string &obj, const std::string &key) {
    std::string needle = "\"" + key + "\":\"";
    size_t pos = obj.find(needle);
    require(pos != std::string::npos);
    pos += needle.size();
    size_t end = obj.find('"', pos);
    require(end != std::string::npos);
    return obj.substr(pos, end - pos);
}

std::vector<long long> json_int_array(const std::string &obj, const std::string &key) {
    std::string needle = "\"" + key + "\":";
    size_t pos = obj.find(needle);
    require(pos != std::string::npos);
    pos = obj.find('[', pos + needle.size());
    require(pos != std::string::npos);
    size_t end = obj.find(']', pos);
    require(end != std::string::npos);
    std::vector<long long> out;
    size_t i = pos + 1;
    while (i < end) {
        while (i < end && (obj[i] == ' ' || obj[i] == ',')) ++i;
        if (i >= end) break;
        size_t j = i;
        while (j < end && (obj[j] == '-' || (obj[j] >= '0' && obj[j] <= '9'))) ++j;
        out.push_back(std::stoll(obj.substr(i, j - i)));
        i = j;
    }
    return out;
}

struct MappedFile {
    std::vector<uint8_t> bytes;
    explicit MappedFile(const std::string &path) {
        std::ifstream in(path, std::ios::binary);
        require(in.good());
        in.seekg(0, std::ios::end);
        auto n = in.tellg();
        require(n > 0);
        bytes.resize(static_cast<size_t>(n));
        in.seekg(0, std::ios::beg);
        in.read(reinterpret_cast<char *>(bytes.data()), n);
        require(in.good());
    }
};

struct Weights {
    MappedFile file;
    std::string header;
    size_t base = 0;

    explicit Weights(const std::string &path) : file(path) {
        require(file.bytes.size() == 421812880);
        uint64_t size = 0;
        std::memcpy(&size, file.bytes.data(), sizeof(size));
        require(size > 0 && size < 1024 * 1024 && size % 8 == 0);
        base = 8 + static_cast<size_t>(size);
        header.assign(reinterpret_cast<const char *>(file.bytes.data() + 8), static_cast<size_t>(size));
    }

    Weight get(const std::string &name, int rows, int cols = 0) {
        auto obj = json_slice_object(header, name + ".weight");
        require(json_string(obj, "dtype") == "BF16");
        auto shape = json_int_array(obj, "shape");
        if (cols) {
            require(shape.size() == 2 && shape[0] == rows && shape[1] == cols);
        } else {
            require(shape.size() == 1 && shape[0] == rows);
        }
        auto range = json_int_array(obj, "data_offsets");
        require(range.size() == 2);
        size_t start = static_cast<size_t>(range[0]), end = static_cast<size_t>(range[1]);
        require(start % 2 == 0 && start < end && end <= file.bytes.size() - base &&
                end - start == 2ULL * rows * std::max(cols, 1));
        return reinterpret_cast<Weight>(file.bytes.data() + base + start);
    }
};

struct Attention {
    Weight q = nullptr, kv = nullptr, out = nullptr, qNorm = nullptr, kNorm = nullptr;
    Floats keys, values;
};

struct Layer {
    Attention self, cross;
    Weight norm1 = nullptr, norm2 = nullptr, norm3 = nullptr, gateUp = nullptr, down = nullptr;

    void load(Weights &w, const std::string &prefix, bool decoder) {
        auto get = [&](const std::string &suffix, int rows, int cols = 0) {
            return w.get(prefix + suffix, rows, cols);
        };
        norm1 = get("norm1", width);
        norm2 = get("norm2", width);
        gateUp = get("mlp.gate_up", 2 * inner, width);
        down = get("mlp.down", width, inner);
        self.q = get("self_attn.qkv", 3 * width, width);
        self.kv = self.q + width * width;
        self.out = get("self_attn.out", width, width);
        self.qNorm = get("self_attn.q_norm", head);
        self.kNorm = get("self_attn.k_norm", head);
        if (decoder) {
            norm3 = get("norm3", width);
            cross.q = get("cross_attn.q_proj", width, width);
            cross.kv = get("cross_attn.kv_proj", 2 * width, width);
            cross.out = get("cross_attn.out", width, width);
            cross.qNorm = get("cross_attn.q_norm", head);
            cross.kNorm = get("cross_attn.k_norm", head);
        }
    }
};

void normalize(float *x, Weight weight, int n) {
    float sum = cblas_sdot(n, x, 1, x, 1);
    float scale = 1.f / std::sqrt(sum / n + 1e-6f);
    float factors[width];
    expand(weight, factors, n);
    for (int i = 0; i < n; ++i) x[i] *= scale * factors[i];
}

Floats normalized(Floats x, Weight w) {
    for (size_t i = 0; i < x.size(); i += width) normalize(x.data() + i, w, width);
    return x;
}

void prepareHeads(Floats &x, Weight norm, int position, bool rotary) {
    for (size_t i = 0; i < x.size(); i += head) {
        float *p = x.data() + i;
        normalize(p, norm, head);
        if (!rotary) continue;
        for (int j = 0; j < head; j += 2) {
            float angle = (position + int(i / width)) * std::pow(10000.f, -float(j) / head);
            float c = std::cos(angle), s = std::sin(angle), a = p[j], b = p[j + 1];
            p[j] = a * c - b * s;
            p[j + 1] = a * s + b * c;
        }
    }
}

} // namespace

struct EnglishTranslator::Network {
    Weights weights;
    Weight embedding = nullptr, encNorm = nullptr, decNorm = nullptr;
    std::array<Layer, layers> encoder{}, decoder{};
    sentencepiece::SentencePieceProcessor tokenizer;
    static constexpr int tileRows = 64;
    Floats tile = Floats(tileRows * inner);

    explicit Network(const std::string &directory)
        : weights(directory + "/model.safetensors") {
        embedding = weights.get("embed_tokens", vocab, width);
        encNorm = weights.get("enc_norm", width);
        decNorm = weights.get("dec_norm", width);
        for (int i = 0; i < layers; ++i) {
            encoder[i].load(weights, "encoder." + std::to_string(i) + ".", false);
            decoder[i].load(weights, "decoder." + std::to_string(i) + ".", true);
        }
        auto status = tokenizer.Load(directory + "/tokenizer.model");
        require(status.ok() && tokenizer.GetPieceSize() == 65536 && tokenizer.bos_id() == bos &&
                tokenizer.eos_id() == eos);
    }

    Floats project(const Floats &x, Weight w, int out, int in = width) {
        int rows = int(x.size()) / in;
        Floats y(rows * out);
        for (int offset = 0; offset < out; offset += tileRows) {
            int count = std::min(tileRows, out - offset);
            expand(w + offset * in, tile.data(), size_t(count * in));
            if (rows == 1) {
                cblas_sgemv(CblasRowMajor, CblasNoTrans, count, in, 1, tile.data(), in,
                            x.data(), 1, 0, y.data() + offset, 1);
            } else {
                cblas_sgemm(CblasRowMajor, CblasNoTrans, CblasTrans, rows, count, in,
                            1, x.data(), in, tile.data(), in, 0, y.data() + offset, out);
            }
        }
        return y;
    }

    Floats embed(const std::vector<int> &ids) {
        Floats x(ids.size() * width);
        for (size_t i = 0; i < ids.size(); ++i) {
            require(ids[i] >= 0 && ids[i] < vocab);
            expand(embedding + ids[i] * width, x.data() + i * width, width);
        }
        cblas_sscal(int(x.size()), std::sqrt(float(width)), x.data(), 1);
        return x;
    }

    void addKeys(Attention &attention, const Floats &x, bool rotary) {
        auto keys = project(x, attention.kv, width);
        auto values = project(x, attention.kv + width * width, width);
        prepareHeads(keys, attention.kNorm, int(attention.keys.size()) / width, rotary);
        if (attention.keys.capacity() == 0) {
            attention.keys = std::move(keys);
            attention.values = std::move(values);
        } else {
            attention.keys.insert(attention.keys.end(), keys.begin(), keys.end());
            attention.values.insert(attention.values.end(), values.begin(), values.end());
        }
    }

    void attend(Floats &state, Weight norm, Attention &attention, bool self) {
        auto x = normalized(state, norm);
        auto q = project(x, attention.q, width);
        prepareHeads(q, attention.qNorm, int(attention.keys.size()) / width, self);
        if (self) addKeys(attention, x, true);
        int length = int(attention.keys.size()) / width;
        Floats scores(length), context(q.size());
        for (size_t i = 0; i < q.size(); i += head) {
            int h = int(i % width);
            cblas_sgemv(CblasRowMajor, CblasNoTrans, length, head, 0.125f,
                        attention.keys.data() + h, width, q.data() + i, 1, 0, scores.data(), 1);
            float highest = *std::max_element(scores.begin(), scores.end()), sum = 0;
            for (float &v : scores) {
                v = std::exp(v - highest);
                sum += v;
            }
            cblas_sgemv(CblasRowMajor, CblasTrans, length, head, 1.f / sum,
                        attention.values.data() + h, width, scores.data(), 1, 0, context.data() + i, 1);
        }
        auto delta = project(context, attention.out, width);
        cblas_saxpy(int(state.size()), 1, delta.data(), 1, state.data(), 1);
    }

    void feedForward(Floats &state, Weight norm, Layer &layer) {
        auto x = normalized(state, norm);
        auto gate = project(x, layer.gateUp, inner);
        auto up = project(x, layer.gateUp + width * inner, inner);
        for (size_t i = 0; i < gate.size(); ++i) gate[i] *= up[i] / (1.f + std::exp(-gate[i]));
        auto delta = project(gate, layer.down, width, inner);
        cblas_saxpy(int(state.size()), 1, delta.data(), 1, state.data(), 1);
    }

    std::vector<int> encode(const std::string &text) {
        if (text.find('\0') != std::string::npos)
            throw std::runtime_error("The text contains an unsupported null character.");
        std::vector<int> ids;
        require(tokenizer.Encode(text, &ids).ok());
        return ids;
    }

    std::string translate(const std::string &text, int target, const std::function<bool(size_t)> &cancelled) {
        auto ids = encode(text);
        if (ids.empty() || ids.size() > maxInput)
            throw std::runtime_error("Choose a shorter passage.");
        for (auto &layer : decoder) {
            Floats().swap(layer.self.keys);
            Floats().swap(layer.self.values);
            Floats().swap(layer.cross.keys);
            Floats().swap(layer.cross.values);
        }
        ids.insert(ids.begin(), target);
        ids.push_back(eos);
        const size_t encoderBytes = ids.size() * (3 * width + 2 * inner) * sizeof(float);
        const size_t crossBytes = ids.size() * 2 * width * sizeof(float);
        if (cancelled(encoderBytes)) return {};
        auto source = embed(ids);
        for (auto &layer : encoder) {
            if (cancelled(encoderBytes)) return {};
            layer.self.keys.clear();
            layer.self.values.clear();
            attend(source, layer.norm1, layer.self, true);
            Floats().swap(layer.self.keys);
            Floats().swap(layer.self.values);
            feedForward(source, layer.norm2, layer);
        }
        source = normalized(std::move(source), encNorm);
        for (auto &layer : decoder) {
            if (cancelled(crossBytes)) return {};
            addKeys(layer.cross, source, false);
            layer.self.keys.reserve(maxOutput * width);
            layer.self.values.reserve(maxOutput * width);
        }
        Floats().swap(source);
        std::vector<int> result;
        std::vector<bool> seen(65536);
        int current = bos;
        for (int step = 0; step < maxOutput; ++step) {
            auto x = embed({current});
            for (auto &layer : decoder) {
                if (cancelled(65536 * sizeof(float))) return {};
                attend(x, layer.norm1, layer.self, true);
                attend(x, layer.norm2, layer.cross, false);
                feedForward(x, layer.norm3, layer);
            }
            auto logits = project(normalized(std::move(x), decNorm), embedding, 65536);
            current = eos;
            for (int token = 4; token < 65536; ++token) {
                if (seen[token]) logits[token] *= logits[token] > 0 ? 1.f / 1.12f : 1.12f;
                if (logits[token] > logits[current]) current = token;
            }
            if (current == eos) {
                std::string output;
                require(tokenizer.Decode(result, &output).ok());
                return output;
            }
            result.push_back(current);
            seen[current] = true;
        }
        throw std::runtime_error("Translation did not finish. Try a shorter transcript.");
    }
};

EnglishTranslator::EnglishTranslator(const std::string &directory)
    : network_(std::make_unique<Network>(directory)) {}

EnglishTranslator::~EnglishTranslator() = default;

bool EnglishTranslator::fits_input(const std::string &text) const {
    try {
        auto ids = network_->encode(text);
        return !ids.empty() && ids.size() <= maxInput;
    } catch (...) {
        return false;
    }
}

std::string EnglishTranslator::translate(const std::string &text,
                                         const std::function<bool(size_t)> &cancelled) {
    auto output = network_->translate(text, translates_to_burmese ? burmese : english, cancelled);
    if (output.empty() && !cancelled(0)) throw std::runtime_error("No translation was produced.");
    return output;
}
