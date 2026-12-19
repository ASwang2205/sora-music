# 空の音 · 桌面交互与视觉设计依据

优先保证三件事。创作时看得清输入内容，切换页面时找得到原来的位置，每次操作都有可辨认的结果。下面的设计取舍面向 Windows 版工作台，数值是项目调校的起点。

## 窗口轮廓

- **让描边跟随同一条轮廓。** [Apple 的同心圆角说明](https://developer.apple.com/documentation/swiftui/concentricrectangle)指出，相邻内外圆弧应共用圆心。对于外半径为 R、描边宽度为 t 的圆弧，把描边中心线内缩 t/2，半径同步减去 t/2。使用连续曲线时让填充和描边复用同一路径。紧贴容器的内层按间距减小圆角，离外框较远的控件按自身尺寸定形。
- **外缘交给一个绘制者。** [微软的桌面圆角说明](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/ui/apply-rounded-corners)明确指出，逐像素透明窗口和自定义窗口区域都无法再使用系统圆角。自绘时用透明像素表达曲线边缘的覆盖率，避免让整数区域再次剪掉这些像素。WPF 的 [AllowsTransparency](https://learn.microsoft.com/en-us/dotnet/api/system.windows.window.allowstransparency) 要求 `WindowStyle=None`。
- **区分直边和曲线。** 用 [WPF 布局取整](https://learn.microsoft.com/en-us/dotnet/api/system.windows.frameworkelement.uselayoutrounding) 让直边贴合设备像素，曲线保留抗锯齿。参照 [Windows 几何设计](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/geometry)，窗口和浮层用较舒展的圆角，常驻按钮更紧凑，最大化时外缘归零。

## 视线与操作路径

- [Apple 的侧栏](https://developer.apple.com/design/human-interface-guidelines/sidebars)和[布局指南](https://developer.apple.com/design/human-interface-guidelines/layout)强调导航可发现、内容对齐和层次清晰。创作台、模型与资源、MCP 接入是同级目的地。打开目录是作品操作，放在导出旁。折叠后保留选中态、图标和悬停提示。切换页面时保持草稿、播放和监控连续。
- [Apple 材质指南](https://developer.apple.com/design/human-interface-guidelines/materials)强调导航和内容的层次。歌词与配置使用稳定的深色底，菜单用略亮的独立表面。强调色优先标记当前页面和主要动作，状态同时提供文字。借用 [WCAG 2.2 对比度目标](https://www.w3.org/WAI/WCAG22/Understanding/contrast-minimum.html)，常规可读文本至少 4.5∶1，大号文字至少 3∶1，渐变按钮检查最不利位置。

## 动效与反馈

- [BewlyCat 按钮](https://github.com/keleus/BewlyCat/blob/b2da32ce7cc690b9774f001d697ffbbbdae4498a/src/components/Button.vue)将悬停、按下缩放和键盘焦点分开处理，[过渡样式](https://github.com/keleus/BewlyCat/blob/b2da32ce7cc690b9774f001d697ffbbbdae4498a/src/styles/transitionAndTransitionGroup.scss)区分页面、菜单和列表。小按钮可借鉴约 95% 的按压比例，宽按钮限制横向收缩量，文字与相邻控件保持稳定。
- [Fluent 时长与缓动](https://learn.microsoft.com/en-us/windows/apps/design/motion/timing-and-easing)列出 83、167、250 毫秒三档参考值。按下立即改变明暗，松开约 170 毫秒复位。页面切换用短距离位移和淡入。快速切换时以最后一次操作为准，避免动画排队。
- [Apple 动效指南](https://developer.apple.com/design/human-interface-guidelines/motion)建议反馈短促且有意义。遵循 [Windows 客户区动画开关](https://learn.microsoft.com/en-us/dotnet/api/system.windows.systemparameters.clientareaanimation)，关闭动画后仍保留焦点、选中态、进度与操作结果。

## 复核方法

以上来源已逐项查阅，以下是界面验收方法。分别在深浅桌面背景、100%、125%、150% 缩放下看四角和细描边，核对窗口实际合成效果和截图。最大化再还原，检查边缘、任务栏、缩放热区。连续切换三个页面、折叠后键盘导航、打开导出菜单、关闭系统动画重试。确认没有遮挡、焦点丢失或重复提交。

## PCL2 节奏对照

按公开源码的标称时间，[主窗口切页](https://github.com/Meloong-Git/PCL/blob/805cbc97a5a9ea0965ead89f94155e5d3b69acf8/Plain%20Craft%20Launcher%202/FormMain.xaml.vb#L1539-L1590)先触发离场，110 毫秒后换入目标页，再等 30 毫秒开始入场。[内容区](https://github.com/Meloong-Git/PCL/blob/805cbc97a5a9ea0965ead89f94155e5d3b69acf8/Plain%20Craft%20Launcher%202/Controls/MyPageRight.vb#L397-L445)各组依次相隔 15 毫秒离场，每组用 70 毫秒向上移 6 个单位并淡出。新内容各组相隔 25 毫秒，从上方 16 个单位处用 100 毫秒淡入，位移叠加 250 和 350 毫秒两条缓动曲线。[选中标记](https://github.com/Meloong-Git/PCL/blob/805cbc97a5a9ea0965ead89f94155e5d3b69acf8/Plain%20Craft%20Launcher%202/Controls/MyListItem.xaml.vb#L442-L459)约 30 毫秒显现，200 至 300 毫秒伸展，120 毫秒收起。[按钮](https://github.com/Meloong-Git/PCL/blob/805cbc97a5a9ea0965ead89f94155e5d3b69acf8/Plain%20Craft%20Launcher%202/Controls/MyButton.xaml.vb#L151-L173)按下约 80 毫秒缩至 95.5% 左右，长按时继续轻微收缩，松开 10 毫秒后用 300 毫秒复位。工作台可借鉴“先确认点击，再分组安放内容”的节奏，始终让监控和播放条留在原位。
