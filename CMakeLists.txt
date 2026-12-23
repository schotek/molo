cmake_minimum_required(VERSION 3.21)
project(molo VERSION 0.5.0 LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_EXPORT_COMPILE_COMMANDS ON)
set(CMAKE_AUTOMOC ON)
set(CMAKE_AUTORCC ON)
if(NOT CMAKE_BUILD_TYPE)
  set(CMAKE_BUILD_TYPE Release)
endif()

find_package(Qt6 REQUIRED COMPONENTS Core Gui Network Qml Quick QuickControls2 DBus Test)
find_package(PkgConfig REQUIRED)
pkg_check_modules(SECRET REQUIRED IMPORTED_TARGET libsecret-1)
pkg_check_modules(CRYPTO REQUIRED IMPORTED_TARGET libcrypto)

# Everything but main.cpp, shared by the app and the tests, so each source
# compiles once and a new file in src/ needs no line here.
file(GLOB molo_sources CONFIGURE_DEPENDS src/*.cpp src/*.h)
list(REMOVE_ITEM molo_sources ${CMAKE_SOURCE_DIR}/src/main.cpp)
add_library(molo_core STATIC ${molo_sources})
target_include_directories(molo_core PUBLIC src)
target_link_libraries(molo_core PUBLIC
  Qt6::Core Qt6::Gui Qt6::Network Qt6::Qml Qt6::Quick Qt6::QuickControls2 Qt6::DBus PkgConfig::SECRET PkgConfig::CRYPTO)
target_compile_options(molo_core PUBLIC -Wall -Wextra)
target_compile_definitions(molo_core PUBLIC MOLO_VERSION="${PROJECT_VERSION}")

add_executable(molo src/main.cpp src/resources.qrc)
target_link_libraries(molo PRIVATE molo_core)
# The tests load the real Main.qml, so they carry the resources too.
enable_testing()
add_executable(molo_tests tests/molo_tests.cpp src/resources.qrc)
target_link_libraries(molo_tests PRIVATE molo_core Qt6::Test)
add_test(NAME molo_tests COMMAND molo_tests)
set_tests_properties(molo_tests PROPERTIES ENVIRONMENT QT_QPA_PLATFORM=offscreen)

# `cmake --install build --prefix ~/.local` puts the app in the launcher
# before it is packaged; a package installs the same files under /usr.
include(GNUInstallDirs)
install(TARGETS molo RUNTIME DESTINATION ${CMAKE_INSTALL_BINDIR})
install(FILES share/molo.desktop DESTINATION ${CMAKE_INSTALL_DATADIR}/applications)
install(FILES share/molo.svg DESTINATION ${CMAKE_INSTALL_DATADIR}/icons/hicolor/scalable/apps)
install(FILES LICENSE DESTINATION ${CMAKE_INSTALL_DATADIR}/licenses/molo)
