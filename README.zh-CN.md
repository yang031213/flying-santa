# 🎅 桌面下雪 · WinterIsComing

中文 | [English](README.md)

让雪落在你的电脑桌面上：雪花会积在窗口和任务栏上，圣诞老人驾着雪橇满屏飞，一路丢下礼物。点击会照常传给下面的窗口，不耽误你工作 ☃️

![桌面上的雪、圣诞树、灯串和圣诞老人](assets/windows-christmas.jpg)

> 图片由 Windows 版的绘图代码直接生成，桌面背景和窗口是示意。

## ✨ 能玩什么

**雪**

- **看雪**：雪花分三层飘落，慢慢积在窗口顶上
- **拖窗口**：上面的雪会滑下来
- **滚雪球**：鼠标在雪上左右滑就行，不用点
- **堆雪人**：按住左键搬雪球，三个叠起来就会长出胡萝卜鼻子、围上红围巾 ⛄

**圣诞**（只有 Windows 版有）

- **圣诞老人**：横穿整个屏幕，高高低低地飞。鼠标在他身上停一下就能拖着走，用力甩出去他会翻跟头，再向你挥手
- **礼物**：点开有四种惊喜：连环烟花、雪人、满场亮灯、喷雪。礼物会落在窗口顶上，拖动窗口就能抖下来
- **圣诞树**：点一下，树会晃，雪会抖下来 🎄
- **砸雪球**：拿雪球扔中圣诞老人，看看会怎样
- **全屏灯串**：三条细细的暖灯从屏幕左边拉到右边，微微发亮
- **平安夜零点**：最后十秒用小灯倒计时，零点全场放烟花，亮起“圣诞快乐” 🎆

![零点的烟花和“圣诞快乐”](assets/windows-midnight.jpg)

所有开关都在屏幕右下角的**圣诞帽图标**里（没看到就点一下 **^**）：暂停、雪量、灯串、圣诞老人、圣诞树、预览零点烟花、清空积雪、玩法说明。菜单会跟着 Windows 的语言显示中文或英文，也可以手动切换。

## 🛠️ 运行 Windows 版

现在还没有打包好的 exe，需要先装 [.NET 8 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)，然后：

```sh
git clone https://github.com/yang031213/flying-santa.git
cd flying-santa/windows
dotnet run -c Release
```

程序不联网，所有代码都在这个仓库里。

## 💻 Mac 和 Linux

也能下雪，但没有上面的圣诞内容。Mac 版可以滚雪球、堆雪人、挂窗口灯串；Linux 版目前只有下雪和积雪。安装方法见[英文说明](README.md)。

## 🎨 自己改

下多大、落多快、雪球能滚多大、圣诞老人飞多快，都在 `windows/Program.cs` 最上面，改个数字重新运行就行。圣诞老人、树、礼物和图标的画法在 `windows/art/sprites.html`。

## 💙 致谢

本项目改自 [yike-shi/WINTER_IS_COMING](https://github.com/yike-shi/WINTER_IS_COMING)，Linux 版由 [YuvrajVerma09arch](https://github.com/YuvrajVerma09arch) 制作。采用 [MIT](LICENSE) 许可证。
