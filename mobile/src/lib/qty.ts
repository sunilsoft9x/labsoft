import { formatQuantity } from './decimal';

/** Thousandths to a short display string: 5000 -> "5", 10500 -> "10.5". */
export function shortQuantity(thousandths: number): string {
  return formatQuantity(thousandths).replace(/\.?0+$/, '');
}
