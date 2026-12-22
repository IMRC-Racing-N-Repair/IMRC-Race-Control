# Optional seeding

Seeding sets the order for Q1. It does not award qualifying positions, TQ or championship points. Existing classes have it off by default.

1. Edit a class and check **Enable seeding before qualifying**. Choose a timed or lap race, heat size, ranking method, number of rounds and best rounds to count. Seeding uses the class qualifying start style and minimum lap time.
2. In **Rounds / Mains**, select **New Round / Mains → Seeding round**. Choose Random, Ranked (manual seeds) or Manual / Driver List. Generate, review and save. Repeat once per round. For all classes, only eligible registered classes run.
3. Run S1, S2 and any further rounds from the dashboard. Print **Overall seeding** or a single completed round from the report menu.
4. Generate **Qualifying round** and choose **Seeding Results**. The class setting selects it by default when scores exist. You can choose a different sort. For mixed defaults, **Class defaults** respects each class setting. Classes without scores use Random.
5. Review each scored class. **Up** and **Down** change the Q1 order. **Reset** restores the calculated order. **Use Random** skips the result for this class. **Use Order** builds the heats with the fastest group last and the highest seed in each group first. Review the heats, move drivers if needed and **Save Changes**.

If Q1 was built early, select an unrun Q1 heat and choose **Review Q1 Seeds**. This keeps the existing roster and heat sizes. Separate combined heats first. Once a Q1 heat in that class has started, the full class cannot be reseeded. Manual changes leave the recorded laps and driver registration seeds intact. The Q1 seed column records the order accepted during review. Later individual moves change the lineup only.

## How ranking works

Only completed heats in the same event and class count. A timed run without enough laps for the selected method has no score. All valid registered drivers remain eligible for Q1.

| Method | Score for one run |
| --- | --- |
| Fastest lap | Lowest lap time |
| Best 2, 3 or 5 consecutive laps | Lowest total for a continuous sequence in one heat |
| Average of best 3 laps | Mean of the three fastest laps in one heat |
| Top 5 average | Mean of the five fastest laps, with slower laps in between allowed |
| Best average (choose laps) | Choose how many fastest laps to average in one heat. Runs with fewer valid laps get no score. |
| Average of all laps | Mean of every valid lap in one heat, including slower laps |
| Most laps / lowest time | Highest lap count, then lowest elapsed time |

Count at most one run per round. For multiple counting rounds, average the selected time scores or total laps and elapsed time for the laps method. Drivers with more counting results rank ahead of drivers with partial results. Ties sort by driver name and then ID. Drivers without scores follow, ordered by manual seed and name.
