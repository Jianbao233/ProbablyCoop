# 双人合伙店 0.3.11.2 ｜ 安卓与 PC 联机测试版

**现在用手机或平板就能开店当房主了。** 两个人可以用两台安卓设备一起玩，也可以一人用安卓、一人用电脑，任选一方开房。每间店仍限两人。

## 开始联机

1. 安卓使用正式移植版 101-Rev5，电脑使用 Windows 1.0.1.5。双方安装同一份 0.3.11.2 测试包。工坊 0.3.11 和早期测试包不能与本包混用。
2. 退出游戏并备份存档和原 Mod。安卓可使用移植版的导入功能，或将解压出的 `probably_coop` 文件夹放到 `Android/data/com.port.probablystolen/files/Mods/`。电脑将同一文件夹放进游戏安装目录下的 `Mods/`。避免同时启用工坊版和本地版。
3. 在「改装件」中确认版本、启用并重启。两台设备连到同一局域网或热点。房主在「双人合伙店」里选择 IPv4 建房，填房主设备在当前网络的 IPv4 地址，端口可以留空。
4. 将完整房间码私发给伙伴。伙伴输入房间码后，房主确认申请，再开新店或继续合作档。若等待确认超时，直接用原房间码重新申请。

## 这次改了什么

- 适配安卓房主和客机的角色状态、随身物品、背包和合作档加载。两边可以分工整理同一家店的库存。
- 安卓房主在店内会看到「有人申请加入」的提示，点一下即可查看和批准。
- 联机期间游戏在前台会保持常亮。切回游戏时会主动检查连接。常亮、入房提醒和返回检查都能在安卓 Mod 设置中单独关闭。请尽量让房主保持前台运行，系统仍可能暂停或关闭后台游戏。
- 伙伴在线时，IPv4 房主可以提前复制一次性免审批重连码。断线后等房间空出，伙伴可在签发后 5 分钟内用它加入一次。重新生成、暂停加入或关房会使旧码失效。**持码人都能使用，只私发给当前伙伴。** 普通码仍需房主确认。

## 实测到哪一步

在同一热点下，用一部手机、一台安卓平板和一台 Windows 电脑两两交换房主，六个方向均已进店。

| 组合 | 已核对的操作和结果 |
| --- | --- |
| 手机与平板互换房主 | 两个方向都完成触屏移物与过夜，双方从第 1 天的 100 元到第 2 天的 95 元。平板开房时还验证了手机强退后用普通码重连，物品位置保留。 |
| 手机或平板开房，电脑加入 | 两组均将 40 件物品中的 1 件移入储藏区。电脑客机重启重连后，前台 39 件、储藏区 1 件，格位、天数和资金与重连前一致。 |
| 电脑开房，手机或平板加入 | 两组都确认了入房向导列出的测试工具差异，再进入店铺并从第 2 天进入第 3 天。手机还验证了重启重连后过夜。 |

一次性码已通过本机 UDP 双端验证，包括过期、撤销和重复使用。真机重连使用普通房间码。跨设备传递一次性码、公网连接、Steam 好友联机和长时间锁屏均未纳入本轮实机验收。

反馈时请注明双方的游戏和 Mod 版本、谁开房、出问题前的操作，以及连接详情中的状态码。截图前请遮住房间码和重连码。

---

# Probably Coop 0.3.11.2 | Android and PC test build

**You can now host a shop on your Android phone or tablet.** Play with another Android device or a Windows PC. Either player can host. Each shop still supports two players.

## How to join

1. Use the Android 101-Rev5 port or Windows 1.0.1.5. Both players need the same 0.3.11.2 test package. Workshop 0.3.11 and earlier test packages are incompatible.
2. Close the game and back up your saves and existing mod. On Android, use the port’s mod importer or put the extracted `probably_coop` folder in `Android/data/com.port.probablystolen/files/Mods/`. On Windows, put the same folder in the game’s `Mods/` directory. Enable only one copy of Probably Coop.
3. Check the version in the Mods menu, enable it and restart. Connect both devices to the same LAN or hotspot. Choose IPv4 hosting and enter the host device’s local IPv4 address. You can leave the port blank.
4. Send the complete room code privately to your partner. Approve their request, then start or resume a co-op shop. If approval times out, your partner can try again with the original code.

## Changes

- Android hosts and guests now use the port’s character, carried item and backpack data when loading a co-op shop. Both players can organize the same stock.
- Android hosts can tap an in-shop banner to review join requests.
- Android keeps the screen awake while the room is in the foreground and checks the connection when you return. You can turn off these features and the join banner individually in the mod settings. Keep the host game in the foreground when possible. Android may suspend or close background apps.
- While your partner is connected, the IPv4 host can copy a one-use rejoin code. Once the guest slot is free, the code allows one entry without another approval within five minutes of issue. Generating a replacement, pausing joins or closing the room cancels it. **Anyone with the code can use it. Share it privately.** Normal room codes still require approval.

## What we tested

An Android phone, an Android tablet and a Windows PC each hosted the other two devices on the same hotspot. All six pairings reached the shop.

| Pairing | Results |
| --- | --- |
| Phone and tablet, swapping hosts | Both runs included moving an item by touch and advancing from day 1 with 100 to day 2 with 95. With the tablet hosting, the phone also rejoined by normal code after a forced close and retained the moved item’s position. |
| Android host, Windows guest | In both runs, one of 40 items went into storage. After restarting and rejoining, the PC showed 39 items up front and one in storage. Positions, day and balance matched. |
| Windows host, Android guest | Both devices reviewed the extra PC test tool in the join wizard, loaded the shop and advanced from day 2 to day 3. The phone also restarted and rejoined before settlement. |

One-use codes passed local two-peer UDP tests for expiry, cancellation and replay. Device tests used normal codes. We did not test transferring one-use codes between devices, public internet connections, Steam friend invites or extended screen locking.

For bug reports, include both game and mod versions, who hosted, the last action taken and any error code in Connection Details. Hide room and rejoin codes in screenshots.
