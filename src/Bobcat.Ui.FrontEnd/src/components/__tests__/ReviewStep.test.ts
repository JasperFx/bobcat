import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import ReviewStep from '../ReviewStep.vue'
import type { SpecReviewStep } from '@/lib/specReview'

/** bobcat#979: a step's grid reads one member per line once its values cell is long. */
const posted: SpecReviewStep = {
  keyword: 'When',
  kind: 'When',
  origin: 'template',
  text: 'BookRoom is posted to "/api/bookings"',
  values: [[0, 8]],
  grid: {
    columns: ['command', 'values'],
    rows: [['BookRoom', 'Email: "ada@example.com", RoomNumber: 101, CheckIn: 2026-09-10, CheckOut: 2026-09-12, TotalCost: nightlyRate * 2']],
  },
  unreadable: ['nightlyRate * 2'],
}

describe('ReviewStep', () => {
  it('breaks a long values cell into one line per member and marks an expression shown as written', () => {
    const wrapper = mount(ReviewStep, { props: { step: posted } })

    const cells = wrapper.findAll('[data-testid="review-grid"] tbody td')
    expect(cells[0]!.text()).toBe('BookRoom')
    expect(cells[1]!.findAll('.bm-cell-line').map((x) => x.text())).toEqual([
      'Email: "ada@example.com",',
      'RoomNumber: 101,',
      'CheckIn: 2026-09-10,',
      'CheckOut: 2026-09-12,',
      'TotalCost: nightlyRate * 2',
    ])
    expect(cells[1]!.find('code.bm-unreadable').text()).toBe('nightlyRate * 2')
  })
})
