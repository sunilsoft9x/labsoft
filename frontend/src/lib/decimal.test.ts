import { describe, expect, it } from 'vitest';
import {
  addQuantities,
  computeLineOutstanding,
  formatDisplayQuantity,
  formatQuantity,
  isValidNonNegativeQuantity,
  isValidQuantity,
  parseQuantityThousandths,
  subtractQuantities,
} from '../lib/decimal';

describe('decimal thousandths helpers', () => {
  it('parses and formats exact 3-decimal quantities without floating point drift', () => {
    expect(parseQuantityThousandths('12.500')).toBe(12500);
    expect(parseQuantityThousandths('0.001')).toBe(1);
    expect(parseQuantityThousandths('10')).toBe(10000);
    expect(formatQuantity(12500)).toBe('12.500');
    expect(addQuantities('0.100', '0.200')).toBe('0.300');
    expect(subtractQuantities('500.000', '4.000')).toBe('496.000');
    expect(subtractQuantities('10.000', '6.000')).toBe('4.000');
    expect(formatDisplayQuantity('6')).toBe('6.000');
  });

  it('rejects invalid formats, negative numbers, and excess decimals', () => {
    expect(parseQuantityThousandths('')).toBeNull();
    expect(parseQuantityThousandths('-1')).toBeNull();
    expect(parseQuantityThousandths('1.2345')).toBeNull();
    expect(parseQuantityThousandths('abc')).toBeNull();
    expect(subtractQuantities('5.000', '6.000')).toBeNull();
  });

  it('enforces whole numbers when allowsFraction is false', () => {
    expect(isValidQuantity('2', false)).toBe(true);
    expect(isValidQuantity('2.000', false)).toBe(true);
    expect(isValidQuantity('2.5', false)).toBe(false);
    expect(isValidQuantity('2.5', true)).toBe(true);
    expect(isValidQuantity('0', true)).toBe(false);
    expect(isValidNonNegativeQuantity('0', true)).toBe(true);
    expect(isValidNonNegativeQuantity('0', false)).toBe(true);
    expect(isValidNonNegativeQuantity('0.5', false)).toBe(false);
    expect(computeLineOutstanding('10.000', '2.500', '0.000', '1.250')).toBe('6.250');
  });
});
