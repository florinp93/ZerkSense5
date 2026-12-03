#pragma once

#include "shared.h"

namespace zerk {

bool OpenShared();
void SetState(DllState state);
void SetApi(DrawApi api);
bool Failed();
void Fail(DllState state);
void InitImGui();
bool ShouldDraw();
void BeginFrame(float width, float height);
void BuildFrame(float width, float height);
void CountFrame();

}
