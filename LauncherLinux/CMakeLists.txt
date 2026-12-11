cmake_minimum_required(VERSION 3.21)
project(NiBuLauncherLinux LANGUAGES CXX)

find_package(Qt6 REQUIRED COMPONENTS Widgets Network)

qt_add_executable(nibu-launcher src/main.cpp src/backend.cpp)
target_compile_features(nibu-launcher PRIVATE cxx_std_17)
target_link_libraries(nibu-launcher PRIVATE Qt6::Widgets Qt6::Network)
qt_add_resources(nibu-launcher launcher_assets PREFIX "/" BASE Skripte FILES Skripte/ico/nibu.ico)

install(TARGETS nibu-launcher RUNTIME DESTINATION .)
install(PROGRAMS start_launcher.sh DESTINATION .)

if(CMAKE_SYSTEM_PROCESSOR MATCHES "^(x86_64|amd64)$")
    set(runtime_arch amd)
elseif(CMAKE_SYSTEM_PROCESSOR MATCHES "^(aarch64|arm64)$")
    set(runtime_arch arm)
endif()

if(runtime_arch AND EXISTS "${CMAKE_CURRENT_SOURCE_DIR}/lib/${runtime_arch}/libQt6Core.so.6")
    install(DIRECTORY "lib/${runtime_arch}" DESTINATION lib PATTERN ".gitkeep" EXCLUDE)
    install(DIRECTORY "plugins/${runtime_arch}" DESTINATION plugins PATTERN ".gitkeep" EXCLUDE)
endif()

set(LAUNCHER_SCRIPTS
    backend-control.sh check_firewall.sh check_install.sh check_task.sh common.sh
    configuration.py edit_ports.sh firewall.sh firewall_install.sh firewall_uninstall.sh
    install.sh kiosk_wait_and_start.sh open_app.sh task_install.sh task_start.sh
    task_stop.sh task_uninstall.sh uninstall.sh watchdog-task.sh)
foreach(script IN LISTS LAUNCHER_SCRIPTS)
    configure_file("Skripte/${script}" "launcher/${script}" COPYONLY)
    install(PROGRAMS "Skripte/${script}" DESTINATION launcher)
endforeach()

set(LAUNCHER_DATA ui/strings.de.json ui/strings.en.json watchdog/_health.txt)
foreach(data IN LISTS LAUNCHER_DATA)
    get_filename_component(directory "${data}" DIRECTORY)
    configure_file("Skripte/${data}" "launcher/${data}" COPYONLY)
    install(FILES "Skripte/${data}" DESTINATION "launcher/${directory}")
endforeach()
