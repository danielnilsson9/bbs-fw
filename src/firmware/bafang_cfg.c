/*
 * bbs-fw
 *
 * Bafang UART Configuration / EggRider C1 Interoperability Layer
 * Released under the GPL License, Version 3
 */

#include "bafang_cfg.h"
#include "app.h"
#include "motor.h"
#include "sensors.h"
#include "uart.h"
#include "watchdog.h"
#include "eventlog.h"
#include "version.h"
#include "util.h"

#include <string.h>

#if EGGRIDER_MODE != EGGRIDER_MODE_OFF

static FW_XDATA uint8_t s_wire_buf[24];

#if EGGRIDER_MODE == EGGRIDER_MODE_VALIDATED_WRITE
static FW_XDATA config_t s_staging_cfg;
#endif

static uint8_t project_wheel_code(uint16_t wheel_x10)
{
	if (wheel_x10 < 160u)
	{
		return 32u;
	}
	if (wheel_x10 > 300u)
	{
		return 60u;
	}
	// 27.5" (273..277 x0.1") maps to code 55 ("700C" in EggRider BafangWheelDiameterEntries)
	if (wheel_x10 >= 273u && wheel_x10 <= 277u)
	{
		return 55u;
	}

	uint8_t inches = (uint8_t)((wheel_x10 + 5u) / 10u);
	if (inches < 16u)
	{
		inches = 16u;
	}
	if (inches > 30u)
	{
		inches = 30u;
	}
	return (uint8_t)(inches * 2u);
}

#if EGGRIDER_MODE == EGGRIDER_MODE_VALIDATED_WRITE
static bool is_valid_wheel_code(uint8_t code)
{
	if (code < 32u || code > 60u)
	{
		return false;
	}
	return ((code & 1u) == 0u) || (code == 55u);
}
#endif

static void send_block_reply(uint8_t block_id, const uint8_t FW_XDATA* payload, uint8_t len)
{
	bool prev_evt = eventlog_is_enabled();
	eventlog_set_enabled(false);

	uint8_t csum = (uint8_t)(block_id + len);
	uart_write(block_id);
	uart_write(len);

	for (uint8_t i = 0; i < len; ++i)
	{
		uint8_t b = payload[i];
		csum = (uint8_t)(csum + b);
		uart_write(b);
	}

	uart_write(csum);
	eventlog_set_enabled(prev_evt);
}

void bafang_cfg_project_version(const config_t FW_XDATA* cfg, uint8_t FW_XDATA* out16)
{
	out16[0] = 'B';
	out16[1] = 'B';
	out16[2] = 'S';
	out16[3] = 'F';

#if defined(BBSHD)
	out16[4] = 'B';
	out16[5] = 'B';
	out16[6] = 'S';
	out16[7] = 'H';
#elif defined(BBS02)
	out16[4] = 'B';
	out16[5] = 'B';
	out16[6] = 'S';
	out16[7] = '2';
#else
	out16[4] = 'T';
	out16[5] = 'S';
	out16[6] = 'D';
	out16[7] = 'Z';
#endif

	out16[8] = '1';
	out16[9] = '1';

	out16[10] = (uint8_t)('0' + (VERSION_MAJOR % 10));
	out16[11] = (uint8_t)('0' + (VERSION_MINOR % 10));
	out16[12] = (uint8_t)('0' + ((VERSION_PATCH / 10) % 10));
	out16[13] = (uint8_t)('0' + (VERSION_PATCH % 10));

	// Code 5 = "24-60V" wide range (allows 18..55 V LVC display/validation on 52 V systems without claiming fixed 60 V)
	out16[14] = BAFANG_VOLTAGE_CODE_24_60V;
	out16[15] = cfg->max_current_amps;
}

void bafang_cfg_project_basic(const config_t FW_XDATA* cfg, uint8_t active_mode, uint8_t FW_XDATA* out24)
{
	static const assist_level_t FW_XDATA* FW_XDATA s_lvl;
	static uint8_t FW_XDATA* FW_XDATA s_cur;
	static uint8_t FW_XDATA* FW_XDATA s_spd;

	s_lvl = (active_mode & 0x01u)
		? &cfg->assist_levels[1][0]
		: &cfg->assist_levels[0][0];
	s_cur = &out24[2];
	s_spd = &out24[12];

	out24[0] = cfg->low_cut_off_v;
	out24[1] = cfg->max_current_amps;

	for (uint8_t i = 0; i < 10u; ++i)
	{
		if ((s_lvl->flags & ASSIST_FLAG_PAS) != 0)
		{
			*s_cur = s_lvl->target_current_percent;
			*s_spd = s_lvl->max_speed_percent;
		}
		else
		{
			*s_cur = 0u;
			*s_spd = 0u;
		}
		++s_lvl;
		++s_cur;
		++s_spd;
	}

	uint16_t wheel_x10 = EXPAND_U16(cfg->wheel_size_inch_x10_u16h, cfg->wheel_size_inch_x10_u16l);
	out24[22] = project_wheel_code(wheel_x10);

	uint8_t sig = cfg->speed_sensor_signals;
	if (sig < 1u)
	{
		sig = 1u;
	}
	if (sig > 63u)
	{
		sig = 63u;
	}
	out24[23] = sig; // SpeedMeterModel = 0x00 (External wheel magnet) | SpeedMeterSignal
}

void bafang_cfg_project_pedal(const config_t FW_XDATA* cfg, uint8_t FW_XDATA* out11)
{
	out11[0] = 3u;     // DoubleSignal-24 (hardware PAS_PULSES_REVOLUTION = 24)
	out11[1] = 0xFFu;  // By Display's Command
	out11[2] = (cfg->max_speed_kph >= 15u && cfg->max_speed_kph <= 40u) ? cfg->max_speed_kph : 0xFFu;
	out11[3] = 1u;     // Start current placeholder (1% initial ramp step; locked)

	uint8_t slow = (uint8_t)((cfg->current_ramp_amps_s + 2u) / 4u);
	if (slow < 1u)
	{
		slow = 1u;
	}
	if (slow > 8u)
	{
		slow = 8u;
	}
	out11[4] = slow;   // Slow-start read projection in 1..8 (locked to preserve exact current_ramp_amps_s)
	out11[5] = cfg->pas_start_delay_pulses;
	out11[6] = 10u;    // Bafang WorkMode constant 0x0A (locked)
	out11[7] = cfg->pas_stop_delay_x100s;
	out11[8] = 8u;     // CurrentDecay placeholder (locked to preserve pas_keep_current_cadence_rpm)
	out11[9] = 0u;     // StopDecay placeholder (locked)
	out11[10] = cfg->pas_keep_current_percent;
}

void bafang_cfg_project_throttle(const config_t FW_XDATA* cfg, uint8_t FW_XDATA* out6)
{
	uint16_t start_mv = EXPAND_U16(cfg->throttle_start_voltage_mv_u16h, cfg->throttle_start_voltage_mv_u16l);
	uint16_t end_mv = EXPAND_U16(cfg->throttle_end_voltage_mv_u16h, cfg->throttle_end_voltage_mv_u16l);

	out6[0] = (uint8_t)((start_mv + 50u) / 100u);
	out6[1] = (uint8_t)((end_mv + 50u) / 100u);
	out6[2] = 1u;     // Current mode (locked)
	out6[3] = 0xFFu;  // By Display's Command (locked)

	uint8_t tspd = 0xFFu;
	if (cfg->throttle_global_spd_lim_opt == THROTTLE_GLOBAL_SPEED_LIMIT_ENABLED)
	{
		uint16_t kph = (uint16_t)(((uint16_t)cfg->max_speed_kph * cfg->throttle_global_spd_lim_percent + 50u) / 100u);
		if (kph >= 15u && kph <= 40u)
		{
			tspd = (uint8_t)kph;
		}
	}
	out6[4] = tspd;   // Gated: 0xFF in Bafang implies 0x16 0x1F display speed cap, which bbs-fw ignores
	out6[5] = cfg->throttle_start_percent;
}

void bafang_cfg_send_version(void)
{
	bafang_cfg_project_version(&g_config, s_wire_buf);
	send_block_reply(BAFANG_CFG_BLOCK_VERSION, s_wire_buf, BAFANG_CFG_LEN_VERSION);
}

void bafang_cfg_send_basic(void)
{
	bafang_cfg_project_basic(&g_config, app_get_operation_mode(), s_wire_buf);
	send_block_reply(BAFANG_CFG_BLOCK_BASIC, s_wire_buf, BAFANG_CFG_LEN_BASIC);
}

void bafang_cfg_send_pedal(void)
{
	bafang_cfg_project_pedal(&g_config, s_wire_buf);
	send_block_reply(BAFANG_CFG_BLOCK_PEDAL, s_wire_buf, BAFANG_CFG_LEN_PEDAL);
}

void bafang_cfg_send_throttle(void)
{
	bafang_cfg_project_throttle(&g_config, s_wire_buf);
	send_block_reply(BAFANG_CFG_BLOCK_THROTTLE, s_wire_buf, BAFANG_CFG_LEN_THROTTLE);
}

void bafang_cfg_send_write_ack(uint8_t block_id, uint8_t status_code)
{
	bool prev_evt = eventlog_is_enabled();
	eventlog_set_enabled(false);

	uart_write(block_id);
	uart_write(status_code);
	uart_write((uint8_t)(block_id + status_code));

	eventlog_set_enabled(prev_evt);
}

uint8_t bafang_cfg_expected_write_len(uint8_t block_id)
{
	switch (block_id)
	{
	case BAFANG_CFG_BLOCK_BASIC:
		return BAFANG_CFG_LEN_BASIC;
	case BAFANG_CFG_BLOCK_PEDAL:
		return BAFANG_CFG_LEN_PEDAL;
	case BAFANG_CFG_BLOCK_THROTTLE:
		return BAFANG_CFG_LEN_THROTTLE;
	case BAFANG_CFG_BLOCK_TORQUE:
		return BAFANG_CFG_LEN_TORQUE;
	default:
		return 0u;
	}
}

#if EGGRIDER_MODE == EGGRIDER_MODE_VALIDATED_WRITE

static uint8_t validate_and_merge_basic(const uint8_t FW_XDATA* rx, uint8_t active_mode)
{
	// Safety-locked fields: Low Battery Protect (err 0) & Limited Current (err 1)
	if (rx[0] != s_wire_buf[0])
	{
		return 0u;
	}
	if (rx[1] != s_wire_buf[1])
	{
		return 1u;
	}

	// Assist 0 is locked to zero pedal assist (preserves independent PAS-0 throttle flags & 100% speed ceiling)
	if (rx[2] != s_wire_buf[2])
	{
		return 2u;
	}
	if (rx[12] != s_wire_buf[12])
	{
		return 3u;
	}

	// Assist 1..9: interleaved Bafang error codes (2+2*i = Current, 3+2*i = Speed)
	assist_level_t FW_XDATA* lvl = (active_mode & 0x01u)
		? &s_staging_cfg.assist_levels[1][1]
		: &s_staging_cfg.assist_levels[0][1];

	for (uint8_t i = 1u; i < 10u; ++i)
	{
		uint8_t flags = lvl->flags;
		uint8_t rx_cur = rx[2u + i];
		if (rx_cur != s_wire_buf[2u + i])
		{
			if (rx_cur > 100u ||
				(flags & ASSIST_FLAG_PAS) == 0 ||
				(flags & ASSIST_FLAG_PAS_TORQUE) != 0)
			{
				return (uint8_t)(2u + (uint8_t)(2u * i));
			}
			lvl->target_current_percent = rx_cur;
		}

		uint8_t rx_spd = rx[12u + i];
		if (rx_spd != s_wire_buf[12u + i])
		{
			if (rx_spd > 100u ||
				(flags & ASSIST_FLAG_PAS) == 0)
			{
				return (uint8_t)(3u + (uint8_t)(2u * i));
			}
			lvl->max_speed_percent = rx_spd;
		}
		++lvl;
	}

	// Wheel diameter (unchanged rounded code retains exact wheel_size_inch_x10)
	if (rx[22] != s_wire_buf[22])
	{
		if (!is_valid_wheel_code(rx[22]))
		{
			return BAFANG_CFG_ERR_GENERIC;
		}
		uint16_t new_wheel_x10 = (uint16_t)rx[22] * 5u;
		s_staging_cfg.wheel_size_inch_x10_u16l = (uint8_t)new_wheel_x10;
		s_staging_cfg.wheel_size_inch_x10_u16h = (uint8_t)(new_wheel_x10 >> 8);
	}

	// Speedmeter model (err 22) & signal magnets/rev (err 23)
	if ((rx[23] & 0xC0u) != (s_wire_buf[23] & 0xC0u))
	{
		return 22u;
	}

	uint8_t rx_sig = rx[23] & 0x3Fu;
	uint8_t cur_sig = s_wire_buf[23] & 0x3Fu;
	if (rx_sig != cur_sig)
	{
		if (!s_staging_cfg.use_speed_sensor || rx_sig < 1u || rx_sig > 16u)
		{
			return 23u;
		}
		s_staging_cfg.speed_sensor_signals = rx_sig;
	}

	return BAFANG_CFG_LEN_BASIC;
}

static uint8_t validate_and_merge_pedal(const uint8_t FW_XDATA* rx)
{
	if (rx[0] != s_wire_buf[0])
	{
		return 0u; // Pedal Type (hardware fixed DoubleSignal-24)
	}
	if (rx[1] != s_wire_buf[1])
	{
		return 1u; // Designated Assist (Display Command only)
	}
	if (rx[2] != s_wire_buf[2])
	{
		return 2u; // Speed Limit (gated: preserves max_speed_kph=98 scale & PAS 1/2 calibration)
	}
	if (rx[3] != s_wire_buf[3])
	{
		return 3u; // Start current (%) (unsupported placeholder)
	}
	if (rx[4] != s_wire_buf[4])
	{
		return 4u; // Slow-Start Mode (gated placeholder; preserves exact current_ramp_amps_s)
	}

	if (rx[5] != s_wire_buf[5])
	{
		if (rx[5] > 24u)
		{
			return 5u; // Startup Degree (Signal No.)
		}
		s_staging_cfg.pas_start_delay_pulses = rx[5];
	}

	if (rx[6] != s_wire_buf[6])
	{
		return 6u; // Work Mode (constant 0x0A)
	}

	if (rx[7] != s_wire_buf[7])
	{
		if (rx[7] < 5u || rx[7] > 100u)
		{
			return 7u; // Time of Stop (50..1000 ms)
		}
		s_staging_cfg.pas_stop_delay_x100s = rx[7];
	}

	if (rx[8] != s_wire_buf[8])
	{
		return 8u; // Current Decay (preserves pas_keep_current_cadence_rpm)
	}
	if (rx[9] != s_wire_buf[9])
	{
		return 9u; // Stop Decay (compile-time constant in bbs-fw)
	}

	if (rx[10] != s_wire_buf[10])
	{
		if (rx[10] < 10u || rx[10] > 100u)
		{
			return 10u; // Keep Current (%)
		}
		s_staging_cfg.pas_keep_current_percent = rx[10];
	}

	return BAFANG_CFG_LEN_PEDAL;
}

static uint8_t validate_and_merge_throttle(const uint8_t FW_XDATA* rx)
{
	// Safety-locked throttle ADC endpoints (preserves exact 1 mV native calibration)
	if (rx[0] != s_wire_buf[0])
	{
		return 0u;
	}
	if (rx[1] != s_wire_buf[1])
	{
		return 1u;
	}
	if (rx[2] != s_wire_buf[2])
	{
		return 2u; // Throttle mode (Current=1 only)
	}
	if (rx[3] != s_wire_buf[3])
	{
		return 3u; // Designated Assist (Display Command=0xFF only)
	}
	if (rx[4] != s_wire_buf[4])
	{
		return 4u; // Speed Limit (gated: bbs-fw ignores 0x16 0x1F display speed cap)
	}

	if (rx[5] != s_wire_buf[5])
	{
		if (rx[5] > 50u)
		{
			return 5u; // Start Current (0..50%)
		}
		s_staging_cfg.throttle_start_percent = rx[5];
	}

	return BAFANG_CFG_LEN_THROTTLE;
}

#endif

uint8_t bafang_cfg_handle_write(uint8_t block_id, const uint8_t FW_XDATA* payload, uint8_t data_len)
{
#if EGGRIDER_MODE == EGGRIDER_MODE_READ_ONLY
	(void)block_id;
	(void)payload;
	(void)data_len;
	return BAFANG_CFG_ERR_GENERIC;
#elif EGGRIDER_MODE == EGGRIDER_MODE_VALIDATED_WRITE
	uint8_t expected_len = bafang_cfg_expected_write_len(block_id);
	if (expected_len == 0u || data_len != expected_len || block_id == BAFANG_CFG_BLOCK_TORQUE)
	{
		return BAFANG_CFG_ERR_GENERIC;
	}

	if (!app_is_programming_safe())
	{
		return BAFANG_CFG_ERR_GENERIC;
	}

	memcpy(&s_staging_cfg, &g_config, sizeof(config_t));
	uint8_t active_mode = app_get_operation_mode();
	uint8_t status = BAFANG_CFG_ERR_GENERIC;

	if (block_id == BAFANG_CFG_BLOCK_BASIC)
	{
		bafang_cfg_project_basic(&g_config, active_mode, s_wire_buf);
		status = validate_and_merge_basic(payload, active_mode);
	}
	else if (block_id == BAFANG_CFG_BLOCK_PEDAL)
	{
		bafang_cfg_project_pedal(&g_config, s_wire_buf);
		status = validate_and_merge_pedal(payload);
	}
	else if (block_id == BAFANG_CFG_BLOCK_THROTTLE)
	{
		bafang_cfg_project_throttle(&g_config, s_wire_buf);
		status = validate_and_merge_throttle(payload);
	}
	else
	{
		return BAFANG_CFG_ERR_GENERIC;
	}

	if (status != expected_len)
	{
		return status;
	}

	bool changed = false;
	watchdog_yeild();
	bool saved = cfgstore_save_config_verified(&s_staging_cfg, &changed);
	watchdog_yeild();

	if (!saved)
	{
		return BAFANG_CFG_ERR_GENERIC;
	}

	if (changed)
	{
		bool prev_evt = eventlog_is_enabled();
		eventlog_set_enabled(false);

		speed_sensor_set_signals_per_rpm(g_config.speed_sensor_signals);
		pas_set_stop_delay((uint16_t)g_config.pas_stop_delay_x100s * 10u);
		app_reload_config();

		// Guarantee programming traffic never commands motor output
		motor_set_target_current(0u);
		motor_disable();

		eventlog_set_enabled(prev_evt);
	}

	return expected_len;
#endif
}

#else
typedef uint8_t bafang_cfg_off_placeholder_t;
#endif
