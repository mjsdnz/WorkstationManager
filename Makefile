CXXFLAGS ?= -O2 -Wall -Wextra
BUILD_DIR ?= build/make
FOUNDATION_DIR ?= external/ProjectFoundation

TEST_BINARY := $(BUILD_DIR)/foundation_test
HEADERS := $(addprefix $(FOUNDATION_DIR)/,foundation.hpp project.hpp module_template.hpp)

.PHONY: all test check
all: $(TEST_BINARY)

$(TEST_BINARY): $(FOUNDATION_DIR)/foundation_test.cpp $(HEADERS)
	mkdir -p "$(BUILD_DIR)"
	$(CXX) $(CPPFLAGS) $(CXXFLAGS) -std=c++17 "$<" $(LDFLAGS) $(LDLIBS) -o "$@"

test: all

test check:
	"$(abspath $(TEST_BINARY))"
