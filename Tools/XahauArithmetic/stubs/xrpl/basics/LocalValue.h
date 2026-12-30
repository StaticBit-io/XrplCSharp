#pragma once
namespace ripple {
template <class T> struct LocalValue { T v; T& operator*() { return v; } T* operator->() { return &v; } };
}
