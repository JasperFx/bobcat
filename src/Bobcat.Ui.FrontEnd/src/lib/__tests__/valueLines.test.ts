import { describe, expect, it } from 'vitest'
import { BREAK_AT, valueLines } from '@/lib/valueLines'

describe('valueLines (bobcat#979)', () => {
  it('leaves a short cell on one line', () => {
    expect(valueLines('RoomNumber: 101, Nightly: 180.00')).toEqual(['RoomNumber: 101, Nightly: 180.00'])
  })

  it('breaks a long cell between its members', () => {
    const cell = 'Email: "ada@example.com", RoomNumber: 101, CheckIn: 2026-09-10, CheckOut: 2026-09-12, CardToken: "tok_visa"'
    expect(cell.length).toBeGreaterThan(BREAK_AT)
    expect(valueLines(cell)).toEqual([
      'Email: "ada@example.com",',
      'RoomNumber: 101,',
      'CheckIn: 2026-09-10,',
      'CheckOut: 2026-09-12,',
      'CardToken: "tok_visa"',
    ])
  })

  it('never breaks inside a string, a nested object or an expression shown as written', () => {
    const cell =
      'Guest: "Lovelace, Ada: guest", Stay: Stay(From: 2026-09-10, To: 2026-09-12), TotalCost: nightlyRate * (@out.DayNumber - @in.DayNumber)'
    expect(valueLines(cell)).toEqual([
      'Guest: "Lovelace, Ada: guest",',
      'Stay: Stay(From: 2026-09-10, To: 2026-09-12),',
      'TotalCost: nightlyRate * (@out.DayNumber - @in.DayNumber)',
    ])
  })

  it('puts the tags on a line of their own', () => {
    expect(valueLines('RoomNumber: 101, Date: 2026-09-10, BookingId: #bk001 tagged [RoomNumber(101), BookingId(#bk001)]')).toEqual([
      'RoomNumber: 101,',
      'Date: 2026-09-10,',
      'BookingId: #bk001',
      'tagged [RoomNumber(101), BookingId(#bk001)]',
    ])
  })

  it('leaves a long cell with one member whole', () => {
    const cell = 'Notes: "' + 'x'.repeat(80) + '"'
    expect(valueLines(cell)).toEqual([cell])
  })
})
