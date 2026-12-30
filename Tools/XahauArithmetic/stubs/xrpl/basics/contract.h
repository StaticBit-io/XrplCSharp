#pragma once
#include <stdexcept>
#include <string>
#include <utility>
namespace ripple {
template <class E, class... Args>
[[noreturn]] inline void Throw(Args&&... args) { throw E(std::forward<Args>(args)...); }
}
