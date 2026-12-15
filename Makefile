# Builds Relay.Tray.exe with MinGW-w64 (MSYS2 MINGW64/UCRT64 shell, or any mingw g++ on PATH).
CXX      ?= g++
WINDRES  ?= windres
CXXFLAGS ?= -std=c++17 -Os -Wall -Wno-missing-field-initializers -ffunction-sections -fdata-sections \
            -D_WIN32_WINNT=0x0A00 -DWINVER=0x0A00
LDFLAGS  ?= -municode -mwindows -static -s -Wl,--gc-sections
LIBS     := -ladvapi32 -lhid -lsetupapi -lcfgmgr32 -lole32 -loleaut32 -lcomctl32 -ldwmapi -lgdi32 -lruntimeobject -lws2_32

SRC := $(wildcard src/*.cpp) $(wildcard src/drivers/*.cpp)
OBJ := $(patsubst src/%.cpp,build/%.o,$(SRC)) build/app_res.o

Relay.Tray.exe: $(OBJ)
	$(CXX) $(LDFLAGS) $^ -o $@ $(LIBS)

build/%.o: src/%.cpp $(wildcard src/*.h src/drivers/*.h)
	@mkdir -p $(dir $@)
	$(CXX) $(CXXFLAGS) -municode -c $< -o $@

build/app_res.o: res/app.rc res/app.manifest res/app.ico
	@mkdir -p build
	$(WINDRES) -i $< -o $@ --include-dir res

clean:
	rm -rf build Relay.Tray.exe

test:
	@mkdir -p build
	$(CXX) -std=c++17 -O2 -Wall tests/widget_actions_test.cpp -o build/widget_actions_test.exe
	./build/widget_actions_test.exe
	$(CXX) -std=c++17 -O2 -Wall tests/aula_battery_test.cpp -o build/aula_battery_test.exe
	./build/aula_battery_test.exe
	$(CXX) -std=c++17 -O2 -Wall tests/rapoo_protocol_test.cpp -o build/rapoo_protocol_test.exe
	./build/rapoo_protocol_test.exe
	$(CXX) $(CXXFLAGS) tests/rapoo_driver_test.cpp src/drivers/rapoo.cpp -o build/rapoo_driver_test.exe
	./build/rapoo_driver_test.exe
	$(CXX) $(CXXFLAGS) tests/ninjutso_driver_test.cpp src/drivers/ninjutso.cpp -o build/ninjutso_driver_test.exe
	./build/ninjutso_driver_test.exe
	$(CXX) -std=c++17 -O2 -Wall tests/galaxy_buds_protocol_test.cpp -o build/galaxy_buds_protocol_test.exe
	./build/galaxy_buds_protocol_test.exe
	$(CXX) -std=c++17 -O2 -Wall tests/igh5000_protocol_test.cpp -o build/igh5000_protocol_test.exe
	./build/igh5000_protocol_test.exe
	$(CXX) -std=c++17 -O2 -Wall tests/estimate_test.cpp -o build/estimate_test.exe
	./build/estimate_test.exe

.PHONY: clean test
