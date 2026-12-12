cmake_minimum_required(VERSION 3.21)
project(CameraWorkerUi LANGUAGES CXX)

find_package(Qt6 REQUIRED COMPONENTS Widgets Network)

qt_add_executable(camera-ui main.cpp)
target_compile_features(camera-ui PRIVATE cxx_std_17)
target_link_libraries(camera-ui PRIVATE Qt6::Widgets Qt6::Network)

install(TARGETS camera-ui RUNTIME DESTINATION .)
