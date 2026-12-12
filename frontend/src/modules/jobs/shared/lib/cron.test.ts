import { describeCron } from './cron';

describe('describeCron', () => {
  it.each([
    ['* * * * *', { key: 'everyMinute' }],
    ['*/1 * * * *', { key: 'everyMinute' }],
    ['*/15 * * * *', { key: 'everyNMinutes', count: 15 }],
    ['5 * * * *', { key: 'hourly', minute: 5 }],
    ['0 2 * * *', { key: 'daily', time: '02:00' }],
    ['30 14 * * *', { key: 'daily', time: '14:30' }],
    ['0 0 2 * * *', { key: 'daily', time: '02:00' }],
    ['0 9 * * 1-5', { key: 'weekly', time: '09:00', days: [1, 2, 3, 4, 5] }],
    ['0 9 * * 0,7,6', { key: 'weekly', time: '09:00', days: [0, 6] }],
    ['0 9 * * 0-6', { key: 'daily', time: '09:00' }],
    ['15 3 1 * *', { key: 'monthly', time: '03:15', day: 1 }],
  ])('reads %s', (cron, expected) => {
    expect(describeCron(cron)).toEqual(expected);
  });

  it.each(['', '0 2 * 6 *', '0 */2 * * *', '0 2,3 * * *', '0 2 1 * 1', '30 0 2 * * *', '61 * * * *', 'every day', '@daily'])(
    'has no reading for "%s"',
    (cron) => {
      expect(describeCron(cron)).toBeNull();
    },
  );

  it('has no reading without a cron', () => {
    expect(describeCron(null)).toBeNull();
  });
});
