use packed_native::{Context, Index, Rect};
use std::{env, fs, hint::black_box, thread, time::{Duration, Instant, SystemTime, UNIX_EPOCH}};

struct Observation {
    phase: &'static str, operation: &'static str, microseconds: f64, repetitions: usize,
    start_unix_ns: u128, end_unix_ns: u128, target_microseconds: f64,
}

fn measure<F: FnMut() -> u64>(phase: &'static str, name: &'static str, minimum_us: f64,
    mut action: F, records: &mut Vec<Observation>) {
    let mut iterations = 1usize;
    let mut run = |n| {
        let start = Instant::now();
        for _ in 0..n { black_box(action()); }
        start.elapsed().as_secs_f64() * 1e6
    };
    while run(iterations) < minimum_us { iterations = iterations.checked_mul(2).unwrap(); }
    let start = SystemTime::now().duration_since(UNIX_EPOCH).unwrap().as_nanos();
    let elapsed = run(iterations);
    let end = SystemTime::now().duration_since(UNIX_EPOCH).unwrap().as_nanos();
    records.push(Observation { phase, operation: name, microseconds: elapsed, repetitions: iterations,
        start_unix_ns: start, end_unix_ns: end, target_microseconds: minimum_us });
}

fn cycle(phase: &'static str, priming: bool, mode: u32, boxes: &[Rect], queries: &[Rect],
    context: &mut Context, expected: &[u64; 4], records: &mut Vec<Observation>, validate_only: bool) {
    if !validate_only {
        measure(phase, "build", if priming { 100000.0 } else { 1000000.0 }, || {
            black_box(Index::build(mode, black_box(boxes))); boxes.len() as u64
        }, records);
    }
    for g in 0..4 {
        let mut action = || {
            let mut sum = 0;
            for i in (g..queries.len()).step_by(4) {
                context.query(queries[i]);
                for id in &context.out { sum += *id as u64 + 1; }
            }
            sum
        };
        assert_eq!(action(), expected[g], "timed native group checksum differs");
        if !validate_only {
            measure(phase, ["query0", "query1", "query2", "query3"][g],
                if priming { 100000.0 } else { 300000.0 }, action, records);
        }
    }
}

fn main() {
    let args: Vec<_> = env::args().collect();
    let mode = match args[2].as_str() { "static" => 0, "geo-hilbert" => 1, "geo-str" => 2, _ => panic!("mode") };
    let validate_only = args.get(3).map(|x| x.as_str()) == Some("validate");
    let text = fs::read_to_string(&args[1]).unwrap();
    let mut rows = text.lines();
    let n: usize = rows.next().unwrap().parse().unwrap();
    let rects: Vec<Rect> = rows.map(|row| {
        let v: Vec<f64> = row.split_whitespace().map(|x| x.parse().unwrap()).collect();
        Rect { x: v[0], y: v[1], max_x: v[2], max_y: v[3] }
    }).collect();
    let boxes = &rects[..n];
    let queries = &rects[n..];
    let mut context = Context::new(mode, boxes);
    let mut expected_groups = [0u64; 4];
    for (q_index, q) in queries.iter().enumerate() {
        context.query(*q);
        let expected: Vec<u32> = boxes.iter().enumerate()
            .filter(|(_,b)| b.x<=q.max_x && b.max_x>=q.x && b.y<=q.max_y && b.max_y>=q.y)
            .map(|(i,_)| i as u32).collect();
        context.out.sort_unstable();
        assert_eq!(context.out, expected, "native result-set mismatch");
        expected_groups[q_index % 4] += expected.iter().map(|x| *x as u64 + 1).sum::<u64>();
    }
    let mut records = Vec::with_capacity(15);
    if validate_only {
        cycle("validate", true, mode, boxes, queries, &mut context, &expected_groups, &mut records, true);
    } else {
        let warmup = Instant::now();
        while warmup.elapsed().as_secs_f64() < 3.0 {
            black_box(Index::build(mode, black_box(boxes)));
            let mut sum = 0u64;
            for q in queries {
                context.query(*q);
                for id in &context.out { sum += *id as u64 + 1; }
            }
            black_box(sum);
        }
        thread::sleep(Duration::from_millis(1));
        cycle("prime0", true, mode, boxes, queries, &mut context, &expected_groups, &mut records, false);
        thread::sleep(Duration::from_millis(1250));
        cycle("prime1", true, mode, boxes, queries, &mut context, &expected_groups, &mut records, false);
        thread::sleep(Duration::from_millis(1250));
        cycle("measured", false, mode, boxes, queries, &mut context, &expected_groups, &mut records, false);
        for r in records.iter().filter(|r| r.phase == "measured") {
            println!("{},{},{},NA", r.operation, r.microseconds / r.repetitions as f64, r.repetitions);
        }
        for r in &records {
            eprintln!("pipeline-record:{{\"Phase\":\"{}\",\"Operation\":\"{}\",\"Microseconds\":{},\"Repetitions\":{},\"StartUnixNs\":{},\"EndUnixNs\":{},\"TargetMicroseconds\":{}}}",
                r.phase,r.operation,r.microseconds,r.repetitions,r.start_unix_ns,r.end_unix_ns,r.target_microseconds);
        }
    }
    eprintln!("validated-groups=4");
    eprintln!("validated={}", queries.len());
}
