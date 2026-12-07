namespace CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;

/// <summary>Core banking's repayment frequency ids (PeriodFrequencyType).</summary>
public enum SimFrequency
{
    Days = 0,
    Weeks = 1,
    Months = 2,
}

/// <summary>Core banking's interest methods (InterestMethod ids).</summary>
public enum SimInterestMethod
{
    DecliningBalance = 0,
    Flat = 1,
}

/// <summary>Core banking's amortisation methods (AmortizationMethod ids).</summary>
public enum SimAmortisation
{
    EqualPrincipal = 0,
    EqualInstallments = 1,
}

/// <summary>Core banking's interest calculation period (InterestCalculationPeriodMethod ids).</summary>
public enum SimInterestPeriod
{
    Daily = 0,
    SameAsRepaymentPeriod = 1,
}

/// <summary>What core banking does with a due date that falls on a non-working day (RepaymentRescheduleType ids).</summary>
public enum SimNonWorkingDayRule
{
    SameDay = 1,
    MoveToNextWorkingDay = 2,
    MoveToPreviousWorkingDay = 4,
}

/// <summary>A holiday as core banking holds it: due dates inside it move to <see cref="RescheduledTo"/>, or to the
/// next working day after it when no date is set.</summary>
public sealed record SimHoliday(DateOnly From, DateOnly To, DateOnly? RescheduledTo = null)
{
    public bool Contains(DateOnly d) => d >= From && d <= To;
}

/// <summary>The organisation's working days and holidays (core banking's /workingdays and /holidays).</summary>
public sealed record SimCalendar(
    IReadOnlySet<DayOfWeek> WorkingDays,
    SimNonWorkingDayRule NonWorkingDayRule,
    IReadOnlyList<SimHoliday> Holidays)
{
    /// <summary>Every day a working day and no holiday: no due date ever moves.</summary>
    public static readonly SimCalendar AllDays = new(Enum.GetValues<DayOfWeek>().ToHashSet(), SimNonWorkingDayRule.SameDay, []);

    public static SimCalendar MondayToFriday(SimNonWorkingDayRule rule, params SimHoliday[] holidays) => new(
        new HashSet<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday },
        rule, holidays);
}

/// <summary>
/// The terms core banking builds a schedule from: the loan's own copy of its product's settings, as
/// LoanApplicationTerms carries them. Every setting the CRMS's golden-master tests exercise is here; the
/// ones core banking has and the CRMS never uses (multi-disbursement, interest recalculation, compounding,
/// variable instalments) are not simulated.
/// </summary>
public sealed record SimScheduleTerms
{
    public decimal Principal { get; init; }
    public int NumberOfRepayments { get; init; } = 1;
    public int RepaymentEvery { get; init; } = 1;
    public SimFrequency Frequency { get; init; } = SimFrequency.Months;
    /// <summary>Nominal rate per year, as a percentage (12 = 12%).</summary>
    public decimal AnnualInterestRate { get; init; }
    public SimInterestMethod InterestMethod { get; init; } = SimInterestMethod.DecliningBalance;
    public SimAmortisation Amortisation { get; init; } = SimAmortisation.EqualPrincipal;
    public SimInterestPeriod InterestPeriod { get; init; } = SimInterestPeriod.SameAsRepaymentPeriod;
    /// <summary>1 = actual (which the schedule generator counts as 365), or 360, 364, 365.</summary>
    public int DaysInYear { get; init; } = 1;
    /// <summary>1 = actual, or 30.</summary>
    public int DaysInMonth { get; init; } = 1;
    /// <summary>The product's installmentAmountInMultiplesOf: the equal instalment is rounded to the nearest
    /// multiple, the last instalment taking the difference. Null rounds to the kobo.</summary>
    public int? InstallmentAmountInMultiplesOf { get; init; }
    public int GraceOnPrincipal { get; init; }
    public int GraceOnInterestPayment { get; init; }
    /// <summary>Interest-free periods (graceOnInterestCharged).</summary>
    public int GraceOnInterestCharged { get; init; }
    /// <summary>Equal-principal loans: the share of principal due each period; the last period takes the rest
    /// (a balloon).</summary>
    public decimal? FixedPrincipalPercentagePerInstallment { get; init; }
    public DateOnly ExpectedDisbursementDate { get; init; }
    /// <summary>The first repayment date when it is not one period after disbursement (a harvest date).</summary>
    public DateOnly? RepaymentsStartingFromDate { get; init; }
    /// <summary>Due dates moved by a reschedule (adjustedDueDate): the schedule continues from the new date.</summary>
    public IReadOnlyList<SimDueDateVariation> DueDateVariations { get; init; } = [];

    public int LoanTermFrequency => NumberOfRepayments * RepaymentEvery;
}

public sealed record SimDueDateVariation(DateOnly From, DateOnly To);

/// <summary>
/// Core banking's schedule generator, ported line for line from the Fineract fork it runs
/// (AbstractLoanScheduleGenerator, DecliningBalance/FlatInterestLoanScheduleGenerator,
/// LoanApplicationTerms, DefaultScheduledDateGenerator, CalendarUtils.adjustDate, Money): the same
/// order of operations and the same rounding, so a schedule from the simulator is the schedule the
/// sandbox would give for the same terms.
/// <list type="bullet">
/// <item>Rates are divided with an 8-significant-digit context, half to even (new MathContext(8, HALF_EVEN)).</item>
/// <item>Interest per period is the balance times the periodic rate, set to 2 places half to even.</item>
/// <item>The equal instalment is worked out in binary floating point (FinanicalFunctions.pmt), then rounded to
/// installmentAmountInMultiplesOf (nearest, a tie going up), then to 2 places.</item>
/// <item>"Actual" days in the year is 365 in the schedule generator, leap years included.</item>
/// <item>A monthly due date keeps a 29th-31st seed day only when the month's clamped date is past the 28th, so
/// a loan seeded on 31 January in a common year falls due on the 28th from February on.</item>
/// </list>
/// </summary>
public static class SimScheduleEngine
{
    private const int McDigits = 8;

    public static List<SimSchedulePeriod> Build(SimScheduleTerms t, SimCalendar? calendar = null)
    {
        calendar ??= SimCalendar.AllDays;
        if (t.NumberOfRepayments < 1)
            throw new ArgumentException("A schedule needs at least one repayment.");

        var n = t.NumberOfRepayments;
        var principal = R2(t.Principal);
        var seed = t.RepaymentsStartingFromDate ?? t.ExpectedDisbursementDate;
        var variations = t.DueDateVariations.ToList();

        // Due dates first: the flat method needs the loan's end date.
        var dates = DueDates(t, calendar, seed, variations, n);
        var loanEnd = dates[^1].Due;

        decimal? fixedEmi = null;
        decimal? fixedPrincipal = null;
        var principalGracePeriods = t.GraceOnPrincipal;
        if (t.Amortisation == SimAmortisation.EqualInstallments && t.InterestMethod == SimInterestMethod.DecliningBalance)
            fixedEmi = Emi(t, principal, n - principalGracePeriods);
        else if (t.Amortisation == SimAmortisation.EqualPrincipal)
            fixedPrincipal = Div(principal, n - principalGracePeriods);

        decimal flatTotalInterest = 0m, flatInterestPerInstalment = 0m, flatTotalDue = 0m;
        if (t.InterestMethod == SimInterestMethod.Flat)
        {
            flatTotalInterest = R2(principal * FlatRateForLoanTerm(t, loanEnd));
            flatInterestPerInstalment = Div(flatTotalInterest, n);
            flatTotalDue = flatTotalInterest - R2(flatInterestPerInstalment * t.GraceOnInterestCharged);
        }

        var periods = new List<SimSchedulePeriod>();
        var balance = principal;
        decimal cumulativePrincipal = 0m, cumulativeInterest = 0m, deferredInterest = 0m;
        var periodStart = t.ExpectedDisbursementDate;

        for (var number = 1; number <= n && balance != 0m; number++)
        {
            var due = dates[number - 1].Due;
            var inPrincipalGrace = number <= t.GraceOnPrincipal;
            var inInterestPaymentGrace = number <= t.GraceOnInterestPayment;
            var interestFree = number <= t.GraceOnInterestCharged;

            decimal interest, principalDue;
            if (t.InterestMethod == SimInterestMethod.DecliningBalance)
            {
                var before = R2(balance * PeriodicRate(t, periodStart, due, seed));
                var after = inInterestPaymentGrace || interestFree ? 0m : before;
                var broughtForward = deferredInterest;
                if (after > 0)
                {
                    interest = broughtForward + after;
                    deferredInterest = 0m;
                }
                else if (interestFree)
                {
                    interest = 0m;
                }
                else
                {
                    interest = 0m;
                    deferredInterest += before;
                }
                var interestForPrincipal = interest > 0 ? interest - broughtForward : deferredInterest - broughtForward;

                principalDue = t.Amortisation == SimAmortisation.EqualInstallments
                    ? (inPrincipalGrace ? 0m : fixedEmi!.Value - interestForPrincipal)
                    : EqualPrincipal(t, principal, fixedPrincipal!.Value, inPrincipalGrace);
                principalDue = AdjustLastPrincipal(principal, cumulativePrincipal, principalDue, number, n);
            }
            else
            {
                interest = FlatInterest(t, number, n, flatTotalInterest, flatInterestPerInstalment, ref deferredInterest);
                principalDue = t.Amortisation == SimAmortisation.EqualPrincipal
                    ? EqualPrincipal(t, principal, fixedPrincipal!.Value, inPrincipalGrace)
                    : inPrincipalGrace ? 0m : Div(principal, n - t.GraceOnPrincipal);
                principalDue = AdjustLastPrincipal(principal, cumulativePrincipal, principalDue, number, n);
                interest = AdjustLastFlatInterest(interest, cumulativeInterest, flatTotalDue, number, n);
            }

            balance -= principalDue;
            if (balance < 0)
            {
                principalDue += balance;
                balance = 0m;
            }
            cumulativePrincipal += principalDue;
            cumulativeInterest += interest;
            periods.Add(new SimSchedulePeriod(number, periodStart, due, principalDue, interest, balance));
            periodStart = due;
        }
        return periods;
    }

    /// <summary>The loan's due dates, as DefaultScheduledDateGenerator and the generator's loop make them: each
    /// date is one period on from the previous unadjusted one, then moved off non-working days and holidays; a
    /// reschedule's adjusted due date replaces one and the schedule continues from it.</summary>
    private static List<(DateOnly Due, DateOnly Actual)> DueDates(SimScheduleTerms t, SimCalendar calendar, DateOnly seed,
        List<SimDueDateVariation> variations, int n)
    {
        var result = new List<(DateOnly, DateOnly)>();
        var actual = t.ExpectedDisbursementDate;
        for (var k = 1; k <= n; k++)
        {
            actual = k == 1 && t.RepaymentsStartingFromDate is { } first
                ? first
                : AdjustMonthEnd(Add(actual, t.Frequency, t.RepaymentEvery), seed, t.Frequency);
            var scheduled = MoveOffNonWorkingDays(actual, calendar);
            var variation = variations.FirstOrDefault(v => v.From == scheduled);
            if (variation is not null)
            {
                scheduled = variation.To;
                actual = variation.To;
            }
            result.Add((scheduled, actual));
        }
        return result;
    }

    public static DateOnly Add(DateOnly d, SimFrequency f, int every) => f switch
    {
        SimFrequency.Days => d.AddDays(every),
        SimFrequency.Weeks => d.AddDays(7 * every),
        _ => d.AddMonths(every),
    };

    /// <summary>CalendarUtils.adjustDate: a monthly date past the 28th is put back on the seed's day where the
    /// month has it. A date the clamp left on the 28th or earlier is left alone.</summary>
    public static DateOnly AdjustMonthEnd(DateOnly date, DateOnly seed, SimFrequency f)
    {
        if (f != SimFrequency.Months || seed.Day <= 28 || date.Day <= 28)
            return date;
        return date.Month switch
        {
            2 => DateTime.IsLeapYear(date.Year) ? new DateOnly(date.Year, 2, 29) : date,
            4 or 6 or 9 or 11 => new DateOnly(date.Year, date.Month, Math.Min(seed.Day, 30)),
            _ => new DateOnly(date.Year, date.Month, seed.Day),
        };
    }

    public static DateOnly MoveOffNonWorkingDays(DateOnly date, SimCalendar calendar)
    {
        var d = date;
        for (var guard = 0; guard < 400; guard++)
        {
            var moved = false;
            while (!calendar.WorkingDays.Contains(d.DayOfWeek) && calendar.NonWorkingDayRule != SimNonWorkingDayRule.SameDay)
            {
                d = calendar.NonWorkingDayRule == SimNonWorkingDayRule.MoveToPreviousWorkingDay ? d.AddDays(-1) : d.AddDays(1);
                moved = true;
            }
            var holiday = calendar.Holidays.FirstOrDefault(h => h.Contains(d));
            if (holiday is not null)
            {
                d = holiday.RescheduledTo ?? holiday.To.AddDays(1);
                moved = true;
            }
            if (!moved)
                return d;
        }
        return d;
    }

    /// <summary>The periodic rate for one period's interest (LoanApplicationTerms.periodicInterestRate).</summary>
    private static decimal PeriodicRate(SimScheduleTerms t, DateOnly start, DateOnly end, DateOnly seed)
    {
        var periodsInYear = PeriodsInOneYear(t);
        if (t.InterestPeriod == SimInterestPeriod.SameAsRepaymentPeriod)
            return Mc(Mc(t.AnnualInterestRate / periodsInYear) / 100m) * t.RepaymentEvery;

        var oneDay = Mc(Mc(t.AnnualInterestRate / periodsInYear) / 100m);
        decimal days = end.DayNumber - start.DayNumber;
        if (t.Frequency == SimFrequency.Months && t.DaysInMonth == 30)
            days = Mc(PeriodsBetween(start, end, seed) * 30m);
        return Mc(oneDay * days);
    }

    /// <summary>The rate the equal instalment is worked out at (pmtForInstallment): days in a month are always 30.</summary>
    private static decimal PmtRate(SimScheduleTerms t)
    {
        var periodsInYear = PeriodsInOneYear(t);
        if (t.InterestPeriod == SimInterestPeriod.SameAsRepaymentPeriod)
            return Mc(Mc(t.AnnualInterestRate / periodsInYear) / 100m) * t.RepaymentEvery;
        var oneDay = Mc(Mc(t.AnnualInterestRate / periodsInYear) / 100m);
        decimal days = t.Frequency switch
        {
            SimFrequency.Months => Mc(t.RepaymentEvery * 30m),
            SimFrequency.Weeks => 7m * t.RepaymentEvery,
            _ => t.RepaymentEvery,
        };
        return Mc(oneDay * days);
    }

    private static decimal PeriodsInOneYear(SimScheduleTerms t)
    {
        if (t.InterestPeriod == SimInterestPeriod.Daily)
            return t.DaysInYear == 1 ? 365m : t.DaysInYear;
        return t.Frequency switch
        {
            SimFrequency.Days => t.DaysInYear == 1 ? 365m : t.DaysInYear,
            SimFrequency.Weeks => 52m,
            _ => 12m,
        };
    }

    /// <summary>calculatePeriodsBetweenDates for monthly loans: whole months plus the share of the next month.</summary>
    private static decimal PeriodsBetween(DateOnly start, DateOnly end, DateOnly seed)
    {
        var months = (end.Year - start.Year) * 12 + end.Month - start.Month;
        if (start.AddMonths(months) > end) months--;
        var after = AdjustMonthEnd(start.AddMonths(months), seed, SimFrequency.Months);
        var next = AdjustMonthEnd(start.AddMonths(months + 1), seed, SimFrequency.Months);
        var left = end.DayNumber - after.DayNumber;
        var inPeriod = next.DayNumber - after.DayNumber;
        return months + (decimal)((double)left / inPeriod);
    }

    /// <summary>calculateFlatInterestRateForLoanTerm: the whole term's rate.</summary>
    private static decimal FlatRateForLoanTerm(SimScheduleTerms t, DateOnly loanEnd)
    {
        var periodsInYear = PeriodsInOneYear(t);
        decimal term = t.LoanTermFrequency;
        if (t.InterestPeriod == SimInterestPeriod.Daily)
            term = loanEnd.DayNumber - t.ExpectedDisbursementDate.DayNumber;
        return Mc(Mc(t.AnnualInterestRate / periodsInYear) / 100m) * term;
    }

    /// <summary>The fixed equal instalment (paymentPerPeriod), in binary floating point as core banking does it.</summary>
    private static decimal Emi(SimScheduleTerms t, decimal principal, int periods)
    {
        var rate = (double)PmtRate(t);
        double payment;
        if (rate == 0)
            payment = -1 * (0 + -(double)principal) / periods;
        else
        {
            var r1 = rate + 1;
            payment = (0 + -(double)principal * Math.Pow(r1, periods)) * rate / (1 * (1 - Math.Pow(r1, periods)));
        }
        if (t.InstallmentAmountInMultiplesOf is { } m and > 0)
            payment = RoundToMultiplesOf(payment, m);
        return R2(decimal.Parse(payment.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Money.roundToMultiplesOf: the nearer multiple, a tie going up.</summary>
    public static double RoundToMultiplesOf(double value, int multiple)
    {
        var ceiling = Math.Ceiling(value / multiple) * multiple;
        var floor = Math.Floor(value / multiple) * multiple;
        return ceiling - value > value - floor ? floor : ceiling;
    }

    private static decimal EqualPrincipal(SimScheduleTerms t, decimal principal, decimal fixedPrincipal, bool inGrace)
    {
        if (inGrace) return 0m;
        return t.FixedPrincipalPercentagePerInstallment is { } pct
            ? Math.Round(principal * pct / 100m, 2, MidpointRounding.ToEven)
            : fixedPrincipal;
    }

    /// <summary>adjustPrincipalIfLastRepaymentPeriod: never more principal than is owed, and the last period
    /// takes whatever is left.</summary>
    private static decimal AdjustLastPrincipal(decimal principal, decimal cumulativeBefore, decimal principalDue, int number, int n)
    {
        var cumulative = cumulativeBefore + principalDue;
        var remaining = principal - cumulative;
        if (remaining < 0)
            return principalDue + remaining;
        if (number == n)
            return principalDue + remaining;
        return principalDue;
    }

    private static decimal FlatInterest(SimScheduleTerms t, int number, int n, decimal total, decimal perInstalment, ref decimal deferred)
    {
        var inPaymentGrace = number <= t.GraceOnInterestPayment;
        var interestFree = number <= t.GraceOnInterestCharged;
        if (t.Amortisation == SimAmortisation.EqualInstallments)
        {
            if (inPaymentGrace || interestFree) return 0m;
            var real = total - perInstalment * t.GraceOnInterestCharged;
            var payingPeriods = n - t.GraceOnInterestPayment - t.GraceOnInterestCharged;
            return Div(real, payingPeriods);
        }
        // Equal principal: interest follows the period and a deferral is paid in the first period after grace.
        if (inPaymentGrace)
        {
            deferred += perInstalment;
            return 0m;
        }
        if (interestFree) return 0m;
        if (number == t.GraceOnInterestPayment + 1 && t.GraceOnInterestPayment > 0)
        {
            var withDeferred = deferred + perInstalment;
            deferred = 0m;
            return withDeferred;
        }
        return perInstalment;
    }

    private static decimal AdjustLastFlatInterest(decimal interest, decimal cumulativeBefore, decimal totalDue, int number, int n)
    {
        var cumulative = cumulativeBefore + interest;
        var remaining = totalDue - cumulative;
        var adjusted = interest;
        if (remaining < 0)
            adjusted = interest + remaining;
        else if (number == n)
            adjusted = interest + remaining;
        return adjusted;
    }

    /// <summary>Money.dividedBy(long, HALF_EVEN): the quotient at the dividend's 2 places.</summary>
    private static decimal Div(decimal amount, int by) =>
        by == 1 ? amount : Math.Round(amount / by, 2, MidpointRounding.ToEven);

    public static decimal R2(decimal v) => Math.Round(v, 2, MidpointRounding.ToEven);

    /// <summary>Rounds to 8 significant digits, half to even: Java's new MathContext(8, HALF_EVEN).</summary>
    public static decimal Mc(decimal value)
    {
        if (value == 0m) return 0m;
        var abs = Math.Abs(value);
        var digitsBeforePoint = 0;
        var probe = abs;
        while (probe >= 1m) { probe /= 10m; digitsBeforePoint++; }
        if (digitsBeforePoint == 0)
        {
            probe = abs;
            while (probe < 0.1m) { probe *= 10m; digitsBeforePoint--; }
        }
        var scale = McDigits - digitsBeforePoint;
        if (scale >= 0)
            return Math.Round(value, Math.Min(scale, 28), MidpointRounding.ToEven);
        var factor = (decimal)Math.Pow(10, -scale);
        return Math.Round(value / factor, 0, MidpointRounding.ToEven) * factor;
    }
}
