# Trackball 61 V3.1 Device Hub ファームウェア

対象は MCK Trackball 61 V3.1（`414D:414E`、左右間 USB-C、RP2040、PMW3389）です。メーカーの `trackballseries/61ctc/v2/splinky` をベースにしています。Device Hub から自動マウスレイヤーの切替先と、最大10レイヤーのLED設定を本体に保存できます。

画面通知用に、通常・精密・スクロールの DPI と自動マウスレイヤーの設定値を Device Hub に返します。キーで切り替えるレイヤーについては、有効な最上位レイヤーと直前のレイヤーを返します。通常と精密（Sniping）の自動切替しきい値を個別に保存でき、精密用を保存するまでは従来のしきい値を両方に使います。

Device Hub 1.13 で同梱する版では、DPI 3 種類、自動マウスレイヤーの戻り時間、右側 OLED の表示モードをアプリから保存できます。OLED のタイピング画面・トラックボール情報の描画は、ビルド元の `61ctc/keymaps/vial/keymap.c` にあります。

Device Hub 1.14 で同梱する版では、右側 OLED に最大 48 フレームの白黒アニメーションを保存できます。`oled_animation.inc` がフレームを受信し、LED 設定とは別のフラッシュ領域に保存して再生します。

自動マウスレイヤーに切り替わっている間に、そのレイヤーで「透過」に割り当てたキーを押すと、戻り時間を待たずに自動切り替えを解除します。その押下は元のレイヤーの割り当てで処理します。

「ボール動作」は、通常のレイヤー操作で有効な最上位レイヤーごとに設定できます。すべてのレイヤーの初期値は「通常」です。「自動切替を抑止」はそのレイヤーでのボール移動による自動切替を止めます。「方向別にキー入力」は移動量が反応距離（4～120 カウント、既定値 24）に達した時点で、縦横のうち移動量が大きい方のキーを入力します。同じ場合は横方向を使います。連続入力をオンにすると、移動を続ける間は移動量を数え直し、40 ms 以上間隔を空けながらキーを繰り返し入力します。オフではひと転がしにつき1回です。70 ms 以上ボールの動きが途切れると、次の動きとして判定します。設定は `motion.inc` が LED・OLED とは別のフラッシュ領域に保存します。旧版の割り当ては反応距離 24、連続入力オフで引き継ぎます。

初回の書き込みで Vial の設定が初期化されるため、Vial で現在のレイアウトをバックアップしてから、左右を個別に書き込みます。書き込みと設定の復元には、MCK と Vial の手順を参照してください。 [MCK のファームウェア手順](https://aldexuan.github.io/MCK/firmware/)

`Trackball61-V3.1-DeviceHub.uf2` は Device Hub の更新画面が使用する同梱ファームウェアです。ここでビルドした UF2 に差し替える場合は、`src/TrackballFirmware.cs` の SHA-256 も更新してから Device Hub をビルドしてください。

## アプリ別の一時レイヤー

Device Hub 1.17 から、コマンド 0 の応答データのバイト 4 が 1 の場合、コマンド 17 で一時レイヤーを指定できます。1～9 は通常のレイヤーと重ね、0 は解除です。キーの解決、ボール動作、LED、画面通知に反映します。手動の MO や TG の状態は個別に保持し、自動マウスレイヤーが有効な間は従来の優先順位を使います。最後の受信から 1.8 秒で一時指定を解除します。設定は RAM 上で管理します。

## ビルド

ARM の QMK ビルド環境を用意し、Device Hub のルートから以下を実行します。

```sh
git clone https://github.com/vial-kb/vial-qmk.git vial-qmk
git -C vial-qmk checkout 00fc4627cd038ac9b7e9b8bf2b40b50e9e88aecb
git -C vial-qmk submodule update --init --recursive
git clone https://github.com/Aldexuan/firmware.git mck-firmware
git -C mck-firmware checkout 7921fd00c00241a9038c29b633d2d5bcf0e9506f
python3 firmware/trackball61_device_hub/prepare.py vial-qmk mck-firmware
make -C vial-qmk trackballseries/61ctc/v2/splinky:vial
```

生成されるファイルは `vial-qmk/trackballseries_61ctc_v2_splinky_vial.uf2` です。`layers.inc`、`motion.inc`、`prepare.py` のライセンスは GPL-2.0-or-later です。
