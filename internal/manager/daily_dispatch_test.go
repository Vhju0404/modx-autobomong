package manager

import "testing"

func TestDailyDispatcher_LoadBalancingAndServerIsolation(t *testing.T) {
	d := NewDailyDispatcher()
	accs := []DailyAccountView{
		{Key: "q1", Name: "Quest1", CharID: 101, ServerID: "sv1", Online: true, DailyOn: true, Role: 0, Need: "gold"},
		{Key: "q2", Name: "Quest2", CharID: 102, ServerID: "sv1", Online: true, DailyOn: true, Role: 0, Need: "gold"},
		{Key: "q3", Name: "Quest3", CharID: 103, ServerID: "sv2", Online: true, DailyOn: true, Role: 0, Need: "gold"},
		{Key: "h1", Name: "GoldHelperA", CharID: 201, ServerID: "sv1", Online: true, DailyOn: true, Role: 1, Ready: true, Spot: "42|7", ServeAll: true},
		{Key: "h2", Name: "GoldHelperB", CharID: 202, ServerID: "sv1", Online: true, DailyOn: true, Role: 1, Ready: true, Spot: "42|9", ServeAll: true},
	}

	res := d.Compute(accs)
	if res.ActivePairs != 2 {
		t.Fatalf("want 2 active pairs on sv1, got %d", res.ActivePairs)
	}
	if res.PeerByKey["q1"] != "42|7|201|GoldHelperA" {
		t.Fatalf("unexpected peer for q1: %q", res.PeerByKey["q1"])
	}
	if res.PeerByKey["q2"] != "42|9|202|GoldHelperB" {
		t.Fatalf("expected q2 balanced to second helper, got: %q", res.PeerByKey["q2"])
	}
	if res.PeerByKey["q3"] != "" {
		t.Fatalf("q3 on sv2 must not pair with sv1 helpers, got: %q", res.PeerByKey["q3"])
	}
	if res.ClientsByKey["h1"] != "101" || res.ClientsByKey["h2"] != "102" {
		t.Fatalf("unexpected clients: h1=%q h2=%q", res.ClientsByKey["h1"], res.ClientsByKey["h2"])
	}
}

func TestDailyDispatcher_StickyPairWhileHelperDeadAndReviving(t *testing.T) {
	d := NewDailyDispatcher()
	step1 := []DailyAccountView{
		{Key: "q1", Name: "Quest1", CharID: 101, ServerID: "sv7", Online: true, DailyOn: true, Role: 0, Need: "gold"},
		{Key: "h1", Name: "Helper1", CharID: 201, ServerID: "sv7", Online: true, DailyOn: true, Role: 1, Ready: true, Spot: "43|7", ServeAll: true},
		{Key: "h2", Name: "Helper2", CharID: 202, ServerID: "sv7", Online: true, DailyOn: true, Role: 1, Ready: true, Spot: "43|8", ServeAll: true},
	}
	r1 := d.Compute(step1)
	if r1.PeerByKey["q1"] != "43|7|201|Helper1" {
		t.Fatalf("expected initial pair with Helper1, got %q", r1.PeerByKey["q1"])
	}

	// Helper1 vừa tự sát -> về nhà -> Ready = false tạm thời; phải GIỮ cặp cũ qua lastSpot!
	step2 := []DailyAccountView{
		{Key: "q1", Name: "Quest1", CharID: 101, ServerID: "sv7", Online: true, DailyOn: true, Role: 0, Need: "gold"},
		{Key: "h1", Name: "Helper1", CharID: 201, ServerID: "sv7", Online: true, DailyOn: true, Role: 1, Ready: false, Spot: "22|0", ServeAll: true},
		{Key: "h2", Name: "Helper2", CharID: 202, ServerID: "sv7", Online: true, DailyOn: true, Role: 1, Ready: true, Spot: "43|8", ServeAll: true},
	}
	r2 := d.Compute(step2)
	if r2.PeerByKey["q1"] != "43|7|201|Helper1" {
		t.Fatalf("expected sticky pair kept at lastSpot 43|7 while h1 revives, got %q", r2.PeerByKey["q1"])
	}

	// Helper1 offline hẳn -> tự động chuyển sang Helper2
	step3 := []DailyAccountView{
		{Key: "q1", Name: "Quest1", CharID: 101, ServerID: "sv7", Online: true, DailyOn: true, Role: 0, Need: "gold"},
		{Key: "h1", Name: "Helper1", CharID: 201, ServerID: "sv7", Online: false, DailyOn: true, Role: 1, Ready: false, Spot: "", ServeAll: true},
		{Key: "h2", Name: "Helper2", CharID: 202, ServerID: "sv7", Online: true, DailyOn: true, Role: 1, Ready: true, Spot: "43|8", ServeAll: true},
	}
	r3 := d.Compute(step3)
	if r3.PeerByKey["q1"] != "43|8|202|Helper2" {
		t.Fatalf("expected failover to Helper2 after h1 offline, got %q", r3.PeerByKey["q1"])
	}
}

func TestDailyDispatcher_KillRoleAndServeListFilter(t *testing.T) {
	d := NewDailyDispatcher()
	accs := []DailyAccountView{
		{Key: "q1", Name: "MainAcc", CharID: 10, ServerID: "sv1", Online: true, DailyOn: true, Role: 0, Need: "kill"},
		{Key: "q2", Name: "OtherAcc", CharID: 11, ServerID: "sv1", Online: true, DailyOn: true, Role: 0, Need: "kill"},
		{Key: "g1", Name: "GoldOnly", CharID: 20, ServerID: "sv1", Online: true, DailyOn: true, Role: 1, Ready: true, Spot: "42|7", ServeAll: true},
		{Key: "c1", Name: "CloneVIP", CharID: 30, ServerID: "sv1", Online: true, DailyOn: true, Role: 2, Ready: true, Spot: "44|5", ServeAll: false, ServeList: "mainacc, boss2"},
	}

	res := d.Compute(accs)
	if res.PeerByKey["q1"] != "44|5|30|CloneVIP" {
		t.Fatalf("expected q1 paired with CloneVIP, got %q", res.PeerByKey["q1"])
	}
	if res.PeerByKey["q2"] != "" {
		t.Fatalf("expected q2 rejected by ServeList, got %q", res.PeerByKey["q2"])
	}
	if res.ClientsByKey["c1"] != "10" {
		t.Fatalf("expected c1 clients=10, got %q", res.ClientsByKey["c1"])
	}

	// q1 xong NV -> Need rỗng -> giải phóng cặp & xóa clients của c1
	accs[0].Need = ""
	res2 := d.Compute(accs)
	if res2.PeerByKey["q1"] != "" || res2.ClientsByKey["c1"] != "" || res2.ActivePairs != 0 {
		t.Fatalf("expected cleared pair after quest done, got peer=%q clients=%q active=%d",
			res2.PeerByKey["q1"], res2.ClientsByKey["c1"], res2.ActivePairs)
	}
}

func TestDailyDispatcher_LiveRoleSwitchClearsBothMaps(t *testing.T) {
	d := NewDailyDispatcher()
	step1 := []DailyAccountView{
		{Key: "a1", Name: "Acc1", CharID: 10, ServerID: "sv1", Online: true, DailyOn: true, Role: 0, Need: "gold"},
		{Key: "a2", Name: "Acc2", CharID: 20, ServerID: "sv1", Online: true, DailyOn: true, Role: 1, Ready: true, Spot: "42|7", ServeAll: true},
	}
	r1 := d.Compute(step1)
	if r1.PeerByKey["a1"] == "" || r1.ClientsByKey["a2"] != "10" {
		t.Fatalf("expected initial pair, got peer=%q clients=%q", r1.PeerByKey["a1"], r1.ClientsByKey["a2"])
	}

	// Đổi nóng vai trò của a1 sang Role 1 (Acc phụ) và a2 sang Role 0 (Acc làm NV)
	step2 := []DailyAccountView{
		{Key: "a1", Name: "Acc1", CharID: 10, ServerID: "sv1", Online: true, DailyOn: true, Role: 1, Ready: false, Spot: "", ServeAll: true},
		{Key: "a2", Name: "Acc2", CharID: 20, ServerID: "sv1", Online: true, DailyOn: true, Role: 0, Need: ""},
	}
	r2 := d.Compute(step2)
	if peer, ok := r2.PeerByKey["a1"]; !ok || peer != "" {
		t.Fatalf("expected PeerByKey[a1] explicitly cleared to empty after switching to helper role, got ok=%v peer=%q", ok, peer)
	}
	if cls, ok := r2.ClientsByKey["a2"]; !ok || cls != "" {
		t.Fatalf("expected ClientsByKey[a2] explicitly cleared to empty after switching to quest role, got ok=%v cls=%q", ok, cls)
	}
}
