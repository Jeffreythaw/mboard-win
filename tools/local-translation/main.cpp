#include "EnglishTranslator.h"

#include <chrono>
#include <cstring>
#include <iostream>
#include <sstream>
#include <string>
#include <vector>

static std::string read_stdin() {
    std::ostringstream oss;
    oss << std::cin.rdbuf();
    return oss.str();
}

int main(int argc, char **argv) {
    if (argc != 3 || (std::strcmp(argv[2], "en") && std::strcmp(argv[2], "my"))) return 2;
    std::string input = read_stdin();
    if (input.empty() || input.size() > 12000) return 2;

    try {
        EnglishTranslator model(argv[1]);
        model.translates_to_burmese = std::strcmp(argv[2], "my") == 0;
        auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(45);

        std::vector<std::string> lines;
        std::string line;
        std::istringstream stream(input);
        // Preserve trailing empty line behaviour like Mac componentsSeparatedByString:@"\n"
        size_t start = 0;
        while (start <= input.size()) {
            size_t end = input.find('\n', start);
            if (end == std::string::npos) {
                line = input.substr(start);
                start = input.size() + 1;
            } else {
                line = input.substr(start, end - start);
                start = end + 1;
            }
            auto trimmed = line;
            trimmed.erase(0, trimmed.find_first_not_of(" \t\r\n"));
            if (!trimmed.empty())
                trimmed.erase(trimmed.find_last_not_of(" \t\r\n") + 1);
            if (trimmed.empty()) {
                lines.push_back(line);
                continue;
            }
            if (!model.fits_input(line)) return 4;
            auto value = model.translate(line, [&](size_t) {
                return std::chrono::steady_clock::now() >= deadline;
            });
            if (value.empty()) return 5;
            lines.push_back(value);
        }

        for (size_t i = 0; i < lines.size(); ++i) {
            if (i) std::cout << '\n';
            std::cout << lines[i];
        }
    } catch (...) {
        return 3;
    }
    return 0;
}
