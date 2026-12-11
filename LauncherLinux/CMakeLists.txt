cmake_minimum_required(VERSION 3.21)
project(NiBuLauncherLinux LANGUAGES CXX)

find_package(Qt6 REQUIRED COMPONENTS Widgets Network)

qt_add_executable(nibu-launcher src/main.cpp src/backend.cpp src/configuration.cpp)
target_compile_features(nibu-launcher PRIVATE cxx_std_17)
target_link_libraries(nibu-launcher PRIVATE Qt6::Widgets Qt6::Network)
qt_add_resources(nibu-launcher launcher_assets PREFIX "/" BASE src FILES src/ico/nibu.ico src/watchdog/_health.txt)

if(CMAKE_SYSTEM_PROCESSOR MATCHES "^(x86_64|amd64)$")
    set(runtime_arch amd)
elseif(CMAKE_SYSTEM_PROCESSOR MATCHES "^(aarch64|arm64)$")
    set(runtime_arch arm)
endif()

if(runtime_arch)
    set_target_properties(nibu-launcher PROPERTIES OUTPUT_NAME "nibu-launcher_${runtime_arch}")
    if(EXISTS "${CMAKE_CURRENT_SOURCE_DIR}/lib/${runtime_arch}/libQt6Core.so.6"
       AND EXISTS "${CMAKE_CURRENT_SOURCE_DIR}/plugins/${runtime_arch}/platforms/libqxcb.so")
        install(DIRECTORY "lib/${runtime_arch}" DESTINATION lib PATTERN ".gitkeep" EXCLUDE)
        install(DIRECTORY "plugins/${runtime_arch}" DESTINATION plugins PATTERN ".gitkeep" EXCLUDE)
    else()
        message(WARNING "Qt-Bundle fehlt. Zum Vorbereiten: ./bundle_qt.sh ${runtime_arch}")
    endif()
endif()

install(TARGETS nibu-launcher RUNTIME DESTINATION .)
install(PROGRAMS start_launcher.sh DESTINATION .)
