#pragma once
#include <functional>
#include <memory>
#include <string>

// Offline MyanmarTranslator-210M-Pro inference (ported from mboard-mac tools/local-translation).
class EnglishTranslator {
public:
    explicit EnglishTranslator(const std::string &directory);
    ~EnglishTranslator();
    EnglishTranslator(const EnglishTranslator &) = delete;
    EnglishTranslator &operator=(const EnglishTranslator &) = delete;
    bool translates_to_burmese = false;
    bool fits_input(const std::string &text) const;
    // cancelled(bytes) may abort; returns empty string on cancel.
    std::string translate(const std::string &text,
                          const std::function<bool(size_t)> &cancelled);

private:
    struct Network;
    std::unique_ptr<Network> network_;
};
