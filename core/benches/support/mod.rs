use std::time::Instant;

// Repeated blocks keep the timer overhead small. Report a per-operation
// p95 over warm blocks, plus sustained throughput over the entire run.
pub fn measure(repeat: usize, width: usize, mut run: impl FnMut()) {
    let block = || {
        for _ in 0..repeat {
            run();
        }
    };
    let mut block = block;
    for _ in 0..25 {
        block();
    }
    let mut samples = [0u128; 5001];
    let start = Instant::now();
    for t in &mut samples {
        let now = Instant::now();
        block();
        *t = now.elapsed().as_nanos();
    }
    let elapsed = start.elapsed().as_secs_f64();
    samples.sort_unstable();
    let n = repeat * width;
    println!(
        "{} {} {}",
        samples[4750] as f64 / n as f64,
        (n * samples.len()) as f64 / elapsed,
        samples.len()
    );
}
