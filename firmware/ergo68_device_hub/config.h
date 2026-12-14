#ifdef RGB_MATRIX_ENABLE
#   define RGBLED_NUM 74  // Number of LEDs
#   undef RGBLED_SPLIT
#   define RGBLED_SPLIT { 37, 37 }  // defaultだと{6, 6}バックライトLEDのみになっている
#   define DRIVER_LED_TOTAL RGBLED_NUM 
#   define SPLIT_TRANSPORT_MIRROR 		// マスターのマトリックス接続状況
#   define SPLIT_LAYER_STATE_ENABLE	// レイヤー状態
#   define SPLIT_LED_STATE_ENABLE		// CapsLockなどのLED点灯状態
#   define SPLIT_MODS_ENABLE			// シフトキーなどのMODキーの状態
#   define SPLIT_WPM_ENABLE			// キーボードWPMの状態
#   define SPLIT_OLED_ENABLE			// OLEDのオン、オフの状態

#endif                                                                                                                                                             
// #define MASTER_LEFT
#define MASTER_RIGHT
#define SPLIT_TRANSACTION_IDS_USER HUB_LIGHT_SYNC
//#define EE_HANDS
