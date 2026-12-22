/*
 * bbs-fw
 *
 * Bafang UART Configuration / EggRider C1 Interoperability Layer
 * Released under the GPL License, Version 3
 */

#ifndef _BAFANG_CFG_H_
#define _BAFANG_CFG_H_

#include "intellisense.h"
#include "fwconfig.h"
#include "cfgstore.h"

#include <stdint.h>
#include <stdbool.h>

#define BAFANG_CFG_BLOCK_VERSION	0x51u
#define BAFANG_CFG_BLOCK_BASIC		0x52u
#define BAFANG_CFG_BLOCK_PEDAL		0x53u
#define BAFANG_CFG_BLOCK_THROTTLE	0x54u
#define BAFANG_CFG_BLOCK_TORQUE		0x55u

#define BAFANG_CFG_LEN_VERSION		16u
#define BAFANG_CFG_LEN_BASIC		24u
#define BAFANG_CFG_LEN_PEDAL		11u
#define BAFANG_CFG_LEN_THROTTLE		6u
#define BAFANG_CFG_LEN_TORQUE		71u

#define BAFANG_CFG_ERR_GENERIC		0xFFu
#define BAFANG_VOLTAGE_CODE_24_60V	5u

#if EGGRIDER_MODE != EGGRIDER_MODE_OFF

void bafang_cfg_project_version(const config_t FW_XDATA* cfg, uint8_t FW_XDATA* out16);
void bafang_cfg_project_basic(const config_t FW_XDATA* cfg, uint8_t active_mode, uint8_t FW_XDATA* out24);
void bafang_cfg_project_pedal(const config_t FW_XDATA* cfg, uint8_t FW_XDATA* out11);
void bafang_cfg_project_throttle(const config_t FW_XDATA* cfg, uint8_t FW_XDATA* out6);

void bafang_cfg_send_version(void);
void bafang_cfg_send_basic(void);
void bafang_cfg_send_pedal(void);
void bafang_cfg_send_throttle(void);
void bafang_cfg_send_write_ack(uint8_t block_id, uint8_t status_code);

uint8_t bafang_cfg_expected_write_len(uint8_t block_id);
uint8_t bafang_cfg_handle_write(uint8_t block_id, const uint8_t FW_XDATA* payload, uint8_t data_len);

#endif

#endif
