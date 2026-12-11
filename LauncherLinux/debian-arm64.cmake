set(CMAKE_SYSTEM_NAME Linux)
set(CMAKE_SYSTEM_PROCESSOR aarch64)
set(CMAKE_CXX_COMPILER aarch64-linux-gnu-g++)

# Debian Multi-Arch installs target libraries in /usr alongside host libraries.
set(ENV{PKG_CONFIG_LIBDIR} "/usr/lib/aarch64-linux-gnu/pkgconfig:/usr/share/pkgconfig")
set(Qt6_DIR "/usr/lib/aarch64-linux-gnu/cmake/Qt6" CACHE PATH "ARM64 Qt package directory")

# Qt's code generators run on the AMD64 build host.
set(QT_HOST_PATH "/usr" CACHE PATH "Host Qt installation")
set(QT_HOST_PATH_CMAKE_DIR "/usr/lib/x86_64-linux-gnu/cmake" CACHE PATH "Host Qt package directory")
